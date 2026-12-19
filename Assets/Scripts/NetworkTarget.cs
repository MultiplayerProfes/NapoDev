using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Sesión 8: Versión multijugador de Target.cs.
/// Cuando cualquier jugador le dispara, envía el daño al Servidor por RPC.
/// El Servidor descuenta la vida, avisa a todos para que parpadee en rojo
/// y, al destruirse, publica un anuncio en el NetworkChat (Kill Feed).
/// </summary>
public class NetworkTarget : NetworkBehaviour, IDamageable
{
    [Header("Estadísticas")]
    [Tooltip("Puntos de vida máximos")]
    public float maxHealth = 50f;

    [Header("Efectos (Opcional)")]
    [Tooltip("Efecto de partículas al destruirse")]
    public GameObject destructionEffect;

    // NetworkVariable sincroniza la vida automáticamente desde el Servidor a todos los Clientes
    private readonly NetworkVariable<float> currentHealth = new NetworkVariable<float>(
        50f,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    private Color originalColor = Color.white;

    void Awake()
    {
        Renderer rend = GetComponent<Renderer>();
        if (rend != null)
        {
            originalColor = rend.material.color;
        }
    }

    public override void OnNetworkSpawn()
    {
        if (IsServer)
        {
            currentHealth.Value = maxHealth;
        }
    }

    /// <summary>
    /// Llamado por Weapon.cs en la PC del jugador que disparó.
    /// </summary>
    public void TakeDamage(float amount)
    {
        if (!IsSpawned) return;

        // Igual que el Chat: le avisamos al Servidor quién disparó y cuánto daño hizo
        TakeDamageServerRpc(amount, GameInputState.LocalPlayerName);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void TakeDamageServerRpc(float amount, string attackerName)
    {
        if (currentHealth.Value <= 0f) return;

        currentHealth.Value -= amount;
        Debug.Log($"[Servidor] {gameObject.name} recibió {amount} de daño de {attackerName}. Vida: {currentHealth.Value}");

        // Avisar a todos los jugadores para que vean el parpadeo rojo
        PlayHitFlashClientRpc();

        if (currentHealth.Value <= 0f)
        {
            // ¡Conectamos el Shooter con el Chat de la Sesión 6 (Kill Feed)!
            if (NetworkChat.Instance != null)
            {
                NetworkChat.Instance.SendSystemAnnouncement($"🎯 {attackerName} destruyó {gameObject.name}!");
            }

            SpawnDestructionEffectClientRpc();

            // Despawn(true) elimina el objeto en el Servidor y en TODOS los Clientes
            NetworkObject.Despawn(true);
        }
    }

    [Rpc(SendTo.ClientsAndHost)]
    private void PlayHitFlashClientRpc()
    {
        Renderer rend = GetComponent<Renderer>();
        if (rend != null)
        {
            rend.material.color = Color.red;
            CancelInvoke(nameof(ResetColor));
            Invoke(nameof(ResetColor), 0.1f);
        }
    }

    private void ResetColor()
    {
        Renderer rend = GetComponent<Renderer>();
        if (rend != null)
        {
            rend.material.color = originalColor;
        }
    }

    [Rpc(SendTo.ClientsAndHost)]
    private void SpawnDestructionEffectClientRpc()
    {
        if (destructionEffect != null)
        {
            Instantiate(destructionEffect, transform.position, transform.rotation);
        }
    }
}
