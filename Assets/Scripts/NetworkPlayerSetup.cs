using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Sesión 7: "Del Texto al Cuerpo".
/// Adapta el Player de las Sesiones 1-4 para multijugador usando IsOwner:
/// - Si ESTE objeto es MÍO (IsOwner): activo mi movimiento, mi cámara y mi arma.
/// - Si es de OTRO jugador (!IsOwner): apago su cámara y controles para no moverlo ni ver por sus ojos.
/// </summary>
public class NetworkPlayerSetup : NetworkBehaviour
{
    [Header("Colores para diferenciar jugadores")]
    public Color[] playerColors = new Color[]
    {
        new Color(0.2f, 0.6f, 1f),   // Azul
        new Color(0.2f, 0.9f, 0.4f), // Verde
        new Color(1f, 0.8f, 0.2f),   // Amarillo
        new Color(1f, 0.3f, 0.7f),   // Rosa
        new Color(0.3f, 0.95f, 0.95f), // Cian
        new Color(1f, 0.5f, 0.1f)    // Naranja
    };

    [Header("Separación de Spawn")]
    [Tooltip("Distancia entre jugadores al aparecer para que no nazcan uno encima del otro")]
    public float spawnSpacing = 2.5f;

    public Color AssignedColor { get; private set; } = Color.white;

    public override void OnNetworkSpawn()
    {
        // 1. Pintamos cada cápsula de un color distinto según su ID de cliente
        ApplyPlayerColor();

        // 2. Buscamos los componentes locales del jugador
        PlayerMovement movement = GetComponent<PlayerMovement>();
        MouseLook mouseLook = GetComponentInChildren<MouseLook>(true);
        Weapon weapon = GetComponentInChildren<Weapon>(true);
        Camera playerCamera = GetComponentInChildren<Camera>(true);
        AudioListener audioListener = GetComponentInChildren<AudioListener>(true);

        // 3. Regla de oro del multijugador: SOLO el dueño (IsOwner) controla este cuerpo
        if (!IsOwner)
        {
            if (movement != null) movement.enabled = false;
            if (mouseLook != null) mouseLook.enabled = false;
            if (weapon != null) weapon.enabled = false;
            if (playerCamera != null) playerCamera.enabled = false;
            if (audioListener != null) audioListener.enabled = false;
            return;
        }

        // Si SÍ soy el dueño: activar todo y ubicarme en un punto libre
        if (movement != null) movement.enabled = true;
        if (mouseLook != null) mouseLook.enabled = true;
        if (weapon != null) weapon.enabled = true;
        if (playerCamera != null) playerCamera.enabled = true;
        if (audioListener != null) audioListener.enabled = true;

        PositionSpawnPoint();

        // Bloqueamos el cursor para empezar a jugar en primera persona
        Cursor.lockState = CursorLockMode.Locked;
        Cursor.visible = false;
    }

    private void PositionSpawnPoint()
    {
        CharacterController controller = GetComponent<CharacterController>();
        if (controller != null) controller.enabled = false;

        if (NetworkGameManager.Instance != null)
        {
            transform.position = NetworkGameManager.Instance.GetSpawnPosition(OwnerClientId);
        }
        else
        {
            // Desplazamos en X según el ID del jugador (0, 2.5, 5.0, ...)
            float xOffset = (OwnerClientId % 6) * spawnSpacing;
            transform.position = new Vector3(xOffset, 1.1f, 0f);
        }

        if (controller != null) controller.enabled = true;
    }

    private void ApplyPlayerColor()
    {
        if (playerColors == null || playerColors.Length == 0) return;

        Renderer rend = GetComponent<Renderer>();
        if (rend != null)
        {
            int colorIndex = (int)(OwnerClientId % (ulong)playerColors.Length);
            AssignedColor = playerColors[colorIndex];
            rend.material.color = AssignedColor;
        }
    }
}
