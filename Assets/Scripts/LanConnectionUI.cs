using System.Net;
using System.Net.Sockets;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using UnityEngine;

/// <summary>
/// Sesión 6 y 9: Menú rápido en pantalla (OnGUI) para crear una sala (Host)
/// o unirse a un compañero por IP local (Cliente) en la red del salón (LAN).
/// </summary>
public class LanConnectionUI : MonoBehaviour
{
    [Header("Configuración por Defecto")]
    public string ipAddress = "127.0.0.1";
    public string portText = "7777";
    public string playerName = "Jugador";

    private string localLanIp = "127.0.0.1";
    private string statusMessage = "";

    void Start()
    {
        // Detectamos automáticamente la IP local de esta PC para dictársela a los compañeros
        localLanIp = GetLocalIPAddress();
        GameInputState.LocalPlayerName = playerName;
    }

    void OnGUI()
    {
        if (NetworkManager.Singleton == null)
        {
            GUI.Box(new Rect(10, 10, 320, 50), "Falta agregar un objeto NetworkManager en la escena.");
            return;
        }

        // Si aún no estamos conectados, mostrar el panel de Host / Cliente
        if (!NetworkManager.Singleton.IsClient && !NetworkManager.Singleton.IsServer)
        {
            DrawConnectionPanel();
        }
        else
        {
            DrawConnectedBar();
        }
    }

    private void DrawConnectionPanel()
    {
        // Aseguramos que el cursor esté libre para poder escribir y hacer clic
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;

        GUI.Box(new Rect(10, 10, 300, 235), "Multijugador Local (LAN)");

        GUI.Label(new Rect(20, 38, 110, 22), "Tu Nombre:");
        playerName = GUI.TextField(new Rect(130, 38, 165, 22), playerName, 20);
        GameInputState.LocalPlayerName = string.IsNullOrWhiteSpace(playerName) ? "Jugador" : playerName.Trim();

        GUI.Label(new Rect(20, 68, 110, 22), "IP del Host:");
        ipAddress = GUI.TextField(new Rect(130, 68, 165, 22), ipAddress, 20);

        GUI.Label(new Rect(20, 98, 110, 22), "Puerto:");
        portText = GUI.TextField(new Rect(130, 98, 165, 22), portText, 6);

        GUI.Label(new Rect(20, 126, 280, 22), $"Tu IP en esta red: {localLanIp}");

        if (GUI.Button(new Rect(20, 155, 130, 32), "Crear Sala (Host)"))
        {
            StartAsHost();
        }

        if (GUI.Button(new Rect(165, 155, 130, 32), "Unirse (Cliente)"))
        {
            StartAsClient();
        }

        if (!string.IsNullOrEmpty(statusMessage))
        {
            GUI.Label(new Rect(20, 195, 280, 40), statusMessage);
        }
    }

    private void DrawConnectedBar()
    {
        string role = NetworkManager.Singleton.IsHost ? $"HOST (Tu IP: {localLanIp})" : $"CLIENTE ({ipAddress})";
        GUI.Box(new Rect(10, 10, 330, 34), "");
        GUI.Label(new Rect(20, 17, 220, 22), role);

        if (GUI.Button(new Rect(245, 14, 88, 25), "Salir"))
        {
            NetworkManager.Singleton.Shutdown();
            GameInputState.IsTypingInChat = false;
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
            statusMessage = "Desconectado.";
        }
    }

    private void StartAsHost()
    {
        if (!TryGetPort(out ushort port)) return;

        UnityTransport transport = NetworkManager.Singleton.GetComponent<UnityTransport>();
        if (transport != null)
        {
            // "0.0.0.0" permite que otras PCs de la misma red Wi-Fi / LAN puedan conectarse a este Host
            transport.SetConnectionData("127.0.0.1", port, "0.0.0.0");
        }

        bool started = NetworkManager.Singleton.StartHost();
        statusMessage = started ? "Sala creada correctamente." : "Error al iniciar como Host.";
    }

    private void StartAsClient()
    {
        if (!TryGetPort(out ushort port)) return;

        UnityTransport transport = NetworkManager.Singleton.GetComponent<UnityTransport>();
        if (transport != null)
        {
            transport.SetConnectionData(ipAddress.Trim(), port);
        }

        bool started = NetworkManager.Singleton.StartClient();
        statusMessage = started ? $"Conectando a {ipAddress}:{port}..." : "Error al conectar como Cliente.";
    }

    private bool TryGetPort(out ushort port)
    {
        if (!ushort.TryParse(portText, out port))
        {
            statusMessage = "Puerto inválido. Usa un número como 7777.";
            return false;
        }
        return true;
    }

    /// <summary>
    /// Obtiene la dirección IPv4 local de la computadora en la red (ej. 192.168.1.25).
    /// </summary>
    private string GetLocalIPAddress()
    {
        try
        {
            var host = Dns.GetHostEntry(Dns.GetHostName());
            foreach (var ip in host.AddressList)
            {
                if (ip.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ip))
                {
                    return ip.ToString();
                }
            }
        }
        catch
        {
            // Si no hay red activa, devolvemos localhost
        }
        return "127.0.0.1";
    }
}
