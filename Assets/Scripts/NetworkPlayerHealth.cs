using System.Collections;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Vida PvP, muerte por disparos, muerte por caída al vacío y Respawn en Red.
/// Se agrega al Prefab del Player (junto con NetworkObject, NetworkTransform y NetworkPlayerSetup).
/// </summary>
public class NetworkPlayerHealth : NetworkBehaviour, IDamageable
{
    [Header("Salud y Respawn")]
    [Tooltip("Vida máxima del jugador")]
    public float maxHealth = 100f;

    [Tooltip("Segundos que tarda en reaparecer después de morir")]
    public float respawnDelay = 3f;

    [Header("Muerte por Caída")]
    [Tooltip("Si el jugador baja de esta altura en Y, muere y reaparece")]
    public float fallDeathY = -10f;

    public readonly NetworkVariable<float> currentHealth = new NetworkVariable<float>(
        100f,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    public readonly NetworkVariable<bool> isDead = new NetworkVariable<bool>(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    private Coroutine respawnCoroutine;
    private float localRespawnCountdown = 0f;
    private GUIStyle hpStyle;
    private GUIStyle deathStyle;

    public override void OnNetworkSpawn()
    {
        if (IsServer)
        {
            currentHealth.Value = maxHealth;
            isDead.Value = false;
        }
    }

    void Update()
    {
        if (!IsSpawned || !IsOwner) return;

        // Cuenta regresiva visual mientras esperamos el respawn
        if (isDead.Value)
        {
            if (localRespawnCountdown > 0f)
            {
                localRespawnCountdown -= Time.deltaTime;
            }
            return;
        }

        // Verificar si el jugador se cayó del mapa
        if (transform.position.y < fallDeathY)
        {
            FallDeathServerRpc();
        }
    }

    /// <summary>
    /// Llamado por Weapon.cs cuando otro jugador nos dispara.
    /// </summary>
    public void TakeDamage(float amount)
    {
        if (!IsSpawned) return;
        TakeDamageServerRpc(amount);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void TakeDamageServerRpc(float amount, RpcParams rpcParams = default)
    {
        if (isDead.Value) return;

        // Durante la pausa entre rondas no se puede hacer daño
        if (NetworkGameManager.Instance != null && NetworkGameManager.Instance.isIntermission.Value)
        {
            return;
        }

        ulong attackerClientId = rpcParams.Receive.SenderClientId;

        // Evitar daño propio accidental
        if (attackerClientId == OwnerClientId) return;

        currentHealth.Value = Mathf.Max(0f, currentHealth.Value - amount);
        PlayHitFlashClientRpc();

        if (currentHealth.Value <= 0f)
        {
            DieOnServer(attackerClientId, diedByFall: false);
        }
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    private void FallDeathServerRpc()
    {
        if (isDead.Value) return;
        DieOnServer(OwnerClientId, diedByFall: true);
    }

    private void DieOnServer(ulong killerClientId, bool diedByFall)
    {
        isDead.Value = true;
        currentHealth.Value = 0f;

        string victimName = NetworkGameManager.Instance != null
            ? NetworkGameManager.Instance.GetPlayerName(OwnerClientId)
            : $"Jugador #{OwnerClientId}";

        if (diedByFall)
        {
            NetworkGameManager.Instance?.RegisterFallDeath(OwnerClientId);
            NetworkChat.Instance?.SendSystemAnnouncement($"💀 {victimName} cayó al vacío.");
        }
        else
        {
            string killerName = NetworkGameManager.Instance != null
                ? NetworkGameManager.Instance.GetPlayerName(killerClientId)
                : $"Jugador #{killerClientId}";

            NetworkGameManager.Instance?.RegisterKill(killerClientId, OwnerClientId);
            NetworkChat.Instance?.SendSystemAnnouncement($"🔫 {killerName} eliminó a {victimName}!");
        }

        SetPlayerAliveStateClientRpc(false, respawnDelay);

        if (respawnCoroutine != null) StopCoroutine(respawnCoroutine);
        respawnCoroutine = StartCoroutine(RespawnAfterDelayServer());
    }

    private IEnumerator RespawnAfterDelayServer()
    {
        yield return new WaitForSeconds(respawnDelay);
        RespawnNowServer();
    }

    /// <summary>
    /// Llamado por NetworkGameManager cuando inicia una nueva ronda.
    /// </summary>
    public void ResetForNewRoundServer()
    {
        if (!IsServer) return;

        if (respawnCoroutine != null)
        {
            StopCoroutine(respawnCoroutine);
            respawnCoroutine = null;
        }

        RespawnNowServer();
    }

    private void RespawnNowServer()
    {
        if (!IsServer) return;

        currentHealth.Value = maxHealth;
        isDead.Value = false;

        Vector3 spawnPos = NetworkGameManager.Instance != null
            ? NetworkGameManager.Instance.GetSpawnPosition(OwnerClientId)
            : new Vector3((OwnerClientId % 6) * 2.5f, 1.5f, 0f);

        SetPlayerAliveStateClientRpc(true, 0f);
        TeleportOwnerClientRpc(spawnPos);
    }

    [Rpc(SendTo.ClientsAndHost)]
    private void SetPlayerAliveStateClientRpc(bool alive, float delaySeconds)
    {
        // Ocultar/mostrar cuerpo y arma del jugador para todos
        Renderer[] renderers = GetComponentsInChildren<Renderer>(true);
        foreach (Renderer rend in renderers)
        {
            rend.enabled = alive;
        }

        CharacterController controller = GetComponent<CharacterController>();
        if (controller != null)
        {
            controller.enabled = alive;
        }

        // Activar/desactivar controles solo en el dueño
        if (IsOwner)
        {
            PlayerMovement movement = GetComponent<PlayerMovement>();
            Weapon weapon = GetComponentInChildren<Weapon>(true);

            if (movement != null) movement.enabled = alive;
            if (weapon != null) weapon.enabled = alive;

            localRespawnCountdown = alive ? 0f : delaySeconds;
        }
    }

    [Rpc(SendTo.ClientsAndHost)]
    private void TeleportOwnerClientRpc(Vector3 newPosition)
    {
        if (!IsOwner) return;

        CharacterController controller = GetComponent<CharacterController>();
        if (controller != null) controller.enabled = false;

        transform.position = newPosition;

        PlayerMovement movement = GetComponent<PlayerMovement>();
        if (movement != null) movement.ResetVelocity();

        if (controller != null) controller.enabled = true;
    }

    [Rpc(SendTo.ClientsAndHost)]
    private void PlayHitFlashClientRpc()
    {
        Renderer rend = GetComponent<Renderer>();
        if (rend != null)
        {
            rend.material.color = Color.red;
            CancelInvoke(nameof(RestoreOriginalColor));
            Invoke(nameof(RestoreOriginalColor), 0.12f);
        }
    }

    private void RestoreOriginalColor()
    {
        Renderer rend = GetComponent<Renderer>();
        NetworkPlayerSetup setup = GetComponent<NetworkPlayerSetup>();
        if (rend != null && setup != null)
        {
            rend.material.color = setup.AssignedColor;
        }
    }

    void OnGUI()
    {
        if (!IsSpawned || !IsOwner) return;

        if (hpStyle == null)
        {
            hpStyle = new GUIStyle(GUI.skin.box)
            {
                alignment = TextAnchor.MiddleCenter,
                fontSize = 16,
                fontStyle = FontStyle.Bold
            };
        }

        if (deathStyle == null)
        {
            deathStyle = new GUIStyle(GUI.skin.box)
            {
                alignment = TextAnchor.MiddleCenter,
                fontSize = 22,
                fontStyle = FontStyle.Bold
            };
        }

        // Indicador de vida abajo a la derecha
        float hpWidth = 170f;
        float hpHeight = 42f;
        GUI.Box(
            new Rect(Screen.width - hpWidth - 15f, Screen.height - hpHeight - 15f, hpWidth, hpHeight),
            $"❤ VIDA: {Mathf.CeilToInt(currentHealth.Value)} / {Mathf.CeilToInt(maxHealth)}",
            hpStyle
        );

        // Cartel de muerte y cuenta regresiva de respawn
        if (isDead.Value)
        {
            float w = 380f;
            float h = 65f;
            int secs = Mathf.Max(1, Mathf.CeilToInt(localRespawnCountdown));
            GUI.Box(
                new Rect((Screen.width - w) * 0.5f, (Screen.height - h) * 0.5f, w, h),
                $"¡HAS MUERTO!\nReapareciendo en {secs}s...",
                deathStyle
            );
        }
    }
}
