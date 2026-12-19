using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Sesión 6: Chat en Red Local (LAN) usando Netcode for GameObjects.
/// Demuestra el flujo fundamental de todo juego multijugador:
///   Cliente --(ServerRpc)--> Servidor --(ClientRpc)--> Todos los Jugadores.
/// En la Sesión 8, este mismo chat se reutiliza automáticamente como Kill Feed.
/// </summary>
public class NetworkChat : NetworkBehaviour
{
    public static NetworkChat Instance { get; private set; }

    [Header("Configuración del Chat")]
    [Tooltip("Tecla para abrir el chat y empezar a escribir")]
    public KeyCode openChatKey = KeyCode.T;

    [Tooltip("Cantidad máxima de mensajes visibles en el historial")]
    public int maxMessages = 15;

    private readonly List<string> messages = new List<string>();
    private string currentInput = "";
    private Vector2 scrollPosition;
    private bool focusTextFieldNextFrame = false;

    private const string ChatInputControlName = "ChatInputField";

    public override void OnNetworkSpawn()
    {
        Instance = this;

        if (IsServer)
        {
            NetworkManager.Singleton.OnClientConnectedCallback += HandleClientConnected;
            NetworkManager.Singleton.OnClientDisconnectCallback += HandleClientDisconnected;

            SendSystemAnnouncement("Sala iniciada. ¡Presiona T para escribir en el chat!");
        }
    }

    public override void OnNetworkDespawn()
    {
        if (IsServer && NetworkManager.Singleton != null)
        {
            NetworkManager.Singleton.OnClientConnectedCallback -= HandleClientConnected;
            NetworkManager.Singleton.OnClientDisconnectCallback -= HandleClientDisconnected;
        }

        if (Instance == this)
        {
            Instance = null;
        }

        GameInputState.IsTypingInChat = false;
    }

    void Update()
    {
        if (!IsSpawned) return;

        // Abrir el chat al presionar T (si no estamos escribiendo ya)
        if (!GameInputState.IsTypingInChat && Input.GetKeyDown(openChatKey))
        {
            OpenChat();
        }
        // Cerrar el chat con Escape
        else if (GameInputState.IsTypingInChat && Input.GetKeyDown(KeyCode.Escape))
        {
            CloseChat();
        }
    }

    private void OpenChat()
    {
        GameInputState.IsTypingInChat = true;
        focusTextFieldNextFrame = true;
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
    }

    private void CloseChat()
    {
        GameInputState.IsTypingInChat = false;
        currentInput = "";
        GUI.FocusControl(null);

        // Solo volvemos a bloquear el cursor si ya hay un jugador FPS activo (Sesión 7+)
        if (HasActiveFPSPlayer())
        {
            Cursor.lockState = CursorLockMode.Locked;
            Cursor.visible = false;
        }
    }

    private bool HasActiveFPSPlayer()
    {
        MouseLook[] cameras = FindObjectsByType<MouseLook>(FindObjectsSortMode.None);
        foreach (MouseLook cam in cameras)
        {
            if (cam.isActiveAndEnabled) return true;
        }
        return false;
    }

    void OnGUI()
    {
        if (!IsSpawned) return;

        float boxWidth = 420f;
        float boxHeight = 230f;
        float x = 10f;
        float y = Screen.height - boxHeight - 10f;

        // Caja del historial de mensajes
        GUI.Box(new Rect(x, y, boxWidth, boxHeight - 35f), "Chat / Eventos (Presiona T para escribir)");

        GUILayout.BeginArea(new Rect(x + 8f, y + 24f, boxWidth - 16f, boxHeight - 65f));
        scrollPosition = GUILayout.BeginScrollView(scrollPosition);
        foreach (string msg in messages)
        {
            GUILayout.Label(msg);
        }
        GUILayout.EndScrollView();
        GUILayout.EndArea();

        // Barra inferior para escribir mensajes
        if (GameInputState.IsTypingInChat)
        {
            // Detectar Enter dentro de OnGUI para enviar el mensaje
            Event e = Event.current;
            bool pressedEnter = e.type == EventType.KeyDown &&
                                (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter);

            GUI.SetNextControlName(ChatInputControlName);
            currentInput = GUI.TextField(new Rect(x, y + boxHeight - 30f, boxWidth - 80f, 26f), currentInput, 120);

            if (focusTextFieldNextFrame)
            {
                GUI.FocusControl(ChatInputControlName);
                focusTextFieldNextFrame = false;
            }

            if (GUI.Button(new Rect(x + boxWidth - 75f, y + boxHeight - 30f, 75f, 26f), "Enviar") || pressedEnter)
            {
                TrySendCurrentMessage();
                if (pressedEnter) e.Use();
            }
        }
        else
        {
            if (GUI.Button(new Rect(x, y + boxHeight - 30f, 160f, 26f), "Escribir mensaje [T]"))
            {
                OpenChat();
            }
        }
    }

    private void TrySendCurrentMessage()
    {
        if (!string.IsNullOrWhiteSpace(currentInput))
        {
            string sender = GameInputState.LocalPlayerName;
            // PASO 1: El cliente envía su mensaje al Servidor mediante un RPC
            SendChatMessageServerRpc(sender, currentInput.Trim());
        }

        CloseChat();
    }

    /// <summary>
    /// Permite que el Servidor publique anuncios automáticos (ej. conexiones o Kill Feed).
    /// </summary>
    public void SendSystemAnnouncement(string text)
    {
        if (!IsServer) return;
        BroadcastMessageClientRpc($"[Sistema] {text}");
    }

    private void HandleClientConnected(ulong clientId)
    {
        SendSystemAnnouncement($"Jugador #{clientId} se unió a la sala.");
    }

    private void HandleClientDisconnected(ulong clientId)
    {
        SendSystemAnnouncement($"Jugador #{clientId} salió de la sala.");
    }

    /// <summary>
    /// PASO 2 (Servidor): Cualquier cliente conectado puede llamar a este método.
    /// El servidor recibe el mensaje, le da formato y lo reenvía a todos.
    /// </summary>
    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void SendChatMessageServerRpc(string senderName, string message, RpcParams rpcParams = default)
    {
        if (string.IsNullOrWhiteSpace(message)) return;

        ulong senderId = rpcParams.Receive.SenderClientId;
        string cleanSender = string.IsNullOrWhiteSpace(senderName) ? $"Jugador #{senderId}" : senderName;
        string formatted = $"{cleanSender}: {message}";

        // PASO 3: El servidor retransmite el mensaje a TODOS (Host y Clientes)
        BroadcastMessageClientRpc(formatted);
    }

    /// <summary>
    /// PASO 3 (Todos): Cada computadora recibe el texto y lo agrega a su pantalla.
    /// </summary>
    [Rpc(SendTo.ClientsAndHost)]
    private void BroadcastMessageClientRpc(string formattedMessage)
    {
        messages.Add(formattedMessage);

        if (messages.Count > maxMessages)
        {
            messages.RemoveAt(0);
        }

        // Bajar el scroll automáticamente al mensaje más reciente
        scrollPosition.y = float.MaxValue;
    }
}
