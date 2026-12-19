using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using UnityEngine;

/// <summary>
/// Datos sincronizados por red de cada jugador para el marcador (Scoreboard con TAB).
/// </summary>
public struct PlayerScoreData : INetworkSerializable, IEquatable<PlayerScoreData>
{
    public ulong ClientId;
    public FixedString32Bytes PlayerName;
    public int Kills;
    public int Deaths;
    public int PingMs;

    public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
    {
        serializer.SerializeValue(ref ClientId);
        serializer.SerializeValue(ref PlayerName);
        serializer.SerializeValue(ref Kills);
        serializer.SerializeValue(ref Deaths);
        serializer.SerializeValue(ref PingMs);
    }

    public bool Equals(PlayerScoreData other)
    {
        return ClientId == other.ClientId &&
               PlayerName.Equals(other.PlayerName) &&
               Kills == other.Kills &&
               Deaths == other.Deaths &&
               PingMs == other.PingMs;
    }
}

/// <summary>
/// Modo de Juego por Rondas (Deathmatch PvP):
/// - Tiempo por ronda + tiempo general de la partida.
/// - Puntaje K/D (Kills / Deaths) y Ping en milisegundos de cada jugador.
/// - Tabla de posiciones al mantener presionada la tecla TAB.
/// - Al terminar una ronda: muestra al ganador unos segundos y reinicia a 0 para la siguiente ronda.
/// </summary>
public class NetworkGameManager : NetworkBehaviour
{
    public static NetworkGameManager Instance { get; private set; }

    [Header("Configuración de Rondas")]
    [Tooltip("Duración de cada ronda en segundos (ej. 90 = 1:30, o 30 para pruebas rápidas)")]
    public float roundDuration = 90f;

    [Tooltip("Segundos mostrando al ganador antes de iniciar la siguiente ronda")]
    public float intermissionDuration = 6f;

    [Header("Puntos de Spawn (Opcional)")]
    [Tooltip("Si los dejas vacíos, el juego reparte a los jugadores automáticamente cerca del origen")]
    public Transform[] spawnPoints;

    [Header("Tecla del Marcador")]
    public KeyCode scoreboardKey = KeyCode.Tab;

    // Variables sincronizadas desde el Servidor hacia todos los Clientes
    public readonly NetworkVariable<int> currentRound = new NetworkVariable<int>(1);
    public readonly NetworkVariable<float> roundTimeRemaining = new NetworkVariable<float>(90f);
    public readonly NetworkVariable<float> totalMatchTime = new NetworkVariable<float>(0f);
    public readonly NetworkVariable<bool> isIntermission = new NetworkVariable<bool>(false);
    public readonly NetworkVariable<float> intermissionTimeRemaining = new NetworkVariable<float>(0f);
    public readonly NetworkVariable<FixedString64Bytes> roundWinnerText = new NetworkVariable<FixedString64Bytes>("");

    public NetworkList<PlayerScoreData> playerScores;

    private float pingUpdateTimer = 0f;
    private GUIStyle headerStyle;
    private GUIStyle bannerStyle;
    private GUIStyle cellStyle;

    void Awake()
    {
        playerScores = new NetworkList<PlayerScoreData>();
    }

    public override void OnNetworkSpawn()
    {
        Instance = this;

        if (IsServer)
        {
            currentRound.Value = 1;
            roundTimeRemaining.Value = roundDuration;
            totalMatchTime.Value = 0f;
            isIntermission.Value = false;
            intermissionTimeRemaining.Value = 0f;
            roundWinnerText.Value = "";

            NetworkManager.Singleton.OnClientDisconnectCallback += HandleClientDisconnected;

            // Registrar al Host inmediatamente si ya está conectado
            EnsurePlayerInScoreboard(NetworkManager.ServerClientId, GameInputState.LocalPlayerName);
        }

        // Cada cliente (incluido el Host) registra su nombre elegido en el Servidor
        RegisterPlayerNameServerRpc(GameInputState.LocalPlayerName);
    }

    public override void OnNetworkDespawn()
    {
        if (IsServer && NetworkManager.Singleton != null)
        {
            NetworkManager.Singleton.OnClientDisconnectCallback -= HandleClientDisconnected;
        }

        if (Instance == this)
        {
            Instance = null;
        }
    }

    void Update()
    {
        if (!IsSpawned || !IsServer) return;

        // 1. Tiempo general de la partida
        totalMatchTime.Value += Time.deltaTime;

        // 2. Reloj de ronda o pantalla de ganador (intermission)
        if (!isIntermission.Value)
        {
            roundTimeRemaining.Value -= Time.deltaTime;
            if (roundTimeRemaining.Value <= 0f)
            {
                roundTimeRemaining.Value = 0f;
                EndCurrentRound();
            }
        }
        else
        {
            intermissionTimeRemaining.Value -= Time.deltaTime;
            if (intermissionTimeRemaining.Value <= 0f)
            {
                StartNextRound();
            }
        }

        // 3. Actualizar Ping (RTT en ms) cada 1 segundo
        pingUpdateTimer += Time.deltaTime;
        if (pingUpdateTimer >= 1f)
        {
            pingUpdateTimer = 0f;
            UpdateAllPingsOnServer();
        }
    }

    /// <summary>
    /// Permite que cualquier jugador envíe su nombre al marcador del Servidor.
    /// </summary>
    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    public void RegisterPlayerNameServerRpc(string playerName, RpcParams rpcParams = default)
    {
        ulong clientId = rpcParams.Receive.SenderClientId;
        string cleanName = string.IsNullOrWhiteSpace(playerName) ? $"Jugador #{clientId}" : playerName.Trim();
        EnsurePlayerInScoreboard(clientId, cleanName);
    }

    private void EnsurePlayerInScoreboard(ulong clientId, string playerName)
    {
        if (!IsServer) return;

        for (int i = 0; i < playerScores.Count; i++)
        {
            if (playerScores[i].ClientId == clientId)
            {
                PlayerScoreData updated = playerScores[i];
                updated.PlayerName = new FixedString32Bytes(playerName);
                playerScores[i] = updated;
                return;
            }
        }

        playerScores.Add(new PlayerScoreData
        {
            ClientId = clientId,
            PlayerName = new FixedString32Bytes(playerName),
            Kills = 0,
            Deaths = 0,
            PingMs = 0
        });
    }

    private void HandleClientDisconnected(ulong clientId)
    {
        if (!IsServer) return;

        for (int i = playerScores.Count - 1; i >= 0; i--)
        {
            if (playerScores[i].ClientId == clientId)
            {
                playerScores.RemoveAt(i);
                break;
            }
        }
    }

    /// <summary>
    /// Suma +1 Kill al atacante y +1 Death a la víctima (solo Servidor).
    /// </summary>
    public void RegisterKill(ulong killerClientId, ulong victimClientId)
    {
        if (!IsServer || isIntermission.Value) return;

        if (killerClientId != victimClientId)
        {
            AddKillToPlayer(killerClientId);
        }
        AddDeathToPlayer(victimClientId);
    }

    /// <summary>
    /// Suma +1 Death por caída al vacío (sin sumar Kill a nadie).
    /// </summary>
    public void RegisterFallDeath(ulong victimClientId)
    {
        if (!IsServer || isIntermission.Value) return;
        AddDeathToPlayer(victimClientId);
    }

    public string GetPlayerName(ulong clientId)
    {
        for (int i = 0; i < playerScores.Count; i++)
        {
            if (playerScores[i].ClientId == clientId)
            {
                return playerScores[i].PlayerName.ToString();
            }
        }
        return $"Jugador #{clientId}";
    }

    public Vector3 GetSpawnPosition(ulong clientId)
    {
        if (spawnPoints != null && spawnPoints.Length > 0)
        {
            int index = (int)(clientId % (ulong)spawnPoints.Length);
            if (spawnPoints[index] != null)
            {
                return spawnPoints[index].position;
            }
        }

        // Posiciones por defecto en círculo para que no nazcan uno encima del otro
        float angle = (clientId % 8) * (Mathf.PI * 2f / 8f);
        float radius = 3.5f;
        return new Vector3(Mathf.Cos(angle) * radius, 1.5f, Mathf.Sin(angle) * radius);
    }

    private void AddKillToPlayer(ulong clientId)
    {
        for (int i = 0; i < playerScores.Count; i++)
        {
            if (playerScores[i].ClientId == clientId)
            {
                PlayerScoreData data = playerScores[i];
                data.Kills += 1;
                playerScores[i] = data;
                return;
            }
        }
    }

    private void AddDeathToPlayer(ulong clientId)
    {
        for (int i = 0; i < playerScores.Count; i++)
        {
            if (playerScores[i].ClientId == clientId)
            {
                PlayerScoreData data = playerScores[i];
                data.Deaths += 1;
                playerScores[i] = data;
                return;
            }
        }
    }

    private void EndCurrentRound()
    {
        isIntermission.Value = true;
        intermissionTimeRemaining.Value = intermissionDuration;

        string winnerBanner = ComputeRoundWinnerText();
        roundWinnerText.Value = new FixedString64Bytes(winnerBanner);

        if (NetworkChat.Instance != null)
        {
            NetworkChat.Instance.SendSystemAnnouncement(winnerBanner);
        }
    }

    private string ComputeRoundWinnerText()
    {
        if (playerScores.Count == 0)
        {
            return $"Fin de Ronda {currentRound.Value}";
        }

        List<PlayerScoreData> sorted = GetSortedScores();
        PlayerScoreData top = sorted[0];

        // Comprobar si hay empate en el primer lugar (mismas Kills y mismas Deaths)
        bool isTie = sorted.Count > 1 &&
                     sorted[1].Kills == top.Kills &&
                     sorted[1].Deaths == top.Deaths;

        if (isTie)
        {
            return $"Empate en Ronda {currentRound.Value} ({top.Kills}K / {top.Deaths}D)";
        }

        return $"Ganador Ronda {currentRound.Value}: {top.PlayerName} ({top.Kills}K / {top.Deaths}D)";
    }

    private void StartNextRound()
    {
        currentRound.Value += 1;
        roundTimeRemaining.Value = roundDuration;
        isIntermission.Value = false;
        intermissionTimeRemaining.Value = 0f;
        roundWinnerText.Value = "";

        // Reiniciar Kills y Deaths de todos a 0 para la nueva ronda
        for (int i = 0; i < playerScores.Count; i++)
        {
            PlayerScoreData data = playerScores[i];
            data.Kills = 0;
            data.Deaths = 0;
            playerScores[i] = data;
        }

        // Reaparecer a todos los jugadores en su punto de spawn con vida llena
        NetworkPlayerHealth[] players = FindObjectsByType<NetworkPlayerHealth>(FindObjectsSortMode.None);
        foreach (NetworkPlayerHealth player in players)
        {
            player.ResetForNewRoundServer();
        }

        if (NetworkChat.Instance != null)
        {
            NetworkChat.Instance.SendSystemAnnouncement($"¡Comienza la Ronda {currentRound.Value}! Todos inician en 0.");
        }
    }

    private void UpdateAllPingsOnServer()
    {
        if (NetworkManager.Singleton == null) return;
        UnityTransport transport = NetworkManager.Singleton.NetworkConfig.NetworkTransport as UnityTransport;
        if (transport == null) return;

        for (int i = 0; i < playerScores.Count; i++)
        {
            PlayerScoreData data = playerScores[i];
            int newPing = 0;

            if (data.ClientId != NetworkManager.ServerClientId)
            {
                try
                {
                    if (NetworkManager.Singleton.ConnectedClients.ContainsKey(data.ClientId))
                    {
                        newPing = (int)transport.GetCurrentRtt(data.ClientId);
                    }
                }
                catch
                {
                    newPing = 0;
                }
            }

            if (data.PingMs != newPing)
            {
                data.PingMs = newPing;
                playerScores[i] = data;
            }
        }
    }

    private List<PlayerScoreData> GetSortedScores()
    {
        List<PlayerScoreData> list = new List<PlayerScoreData>(playerScores.Count);
        for (int i = 0; i < playerScores.Count; i++)
        {
            list.Add(playerScores[i]);
        }

        // Ordenar por mayor cantidad de Kills, y en caso de empate, menos Deaths
        list.Sort((a, b) =>
        {
            int cmp = b.Kills.CompareTo(a.Kills);
            return cmp != 0 ? cmp : a.Deaths.CompareTo(b.Deaths);
        });

        return list;
    }

    private static string FormatTime(float seconds)
    {
        int total = Mathf.Max(0, Mathf.CeilToInt(seconds));
        int mins = total / 60;
        int secs = total % 60;
        return $"{mins:00}:{secs:00}";
    }

    void OnGUI()
    {
        if (!IsSpawned) return;

        InitStyles();
        DrawTopMatchHUD();

        if (isIntermission.Value)
        {
            DrawRoundWinnerBanner();
        }

        // Mostrar tabla de puntajes al mantener TAB (o automáticamente durante el descanso entre rondas)
        if (Input.GetKey(scoreboardKey) || isIntermission.Value)
        {
            DrawScoreboard();
        }
    }

    private void InitStyles()
    {
        if (headerStyle == null)
        {
            headerStyle = new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.MiddleCenter,
                fontSize = 15,
                fontStyle = FontStyle.Bold
            };
        }

        if (bannerStyle == null)
        {
            bannerStyle = new GUIStyle(GUI.skin.box)
            {
                alignment = TextAnchor.MiddleCenter,
                fontSize = 20,
                fontStyle = FontStyle.Bold
            };
        }

        if (cellStyle == null)
        {
            cellStyle = new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.MiddleCenter,
                fontSize = 14
            };
        }
    }

    private void DrawTopMatchHUD()
    {
        float width = 340f;
        float height = 56f;
        float x = (Screen.width - width) * 0.5f;

        GUI.Box(new Rect(x, 10f, width, height), "");
        GUI.Label(
            new Rect(x, 14f, width, 24f),
            $"RONDA {currentRound.Value}  |  TIEMPO: {FormatTime(roundTimeRemaining.Value)}",
            headerStyle
        );
        GUI.Label(
            new Rect(x, 38f, width, 22f),
            $"Partida total: {FormatTime(totalMatchTime.Value)}   |   [TAB] Puntajes",
            cellStyle
        );
    }

    private void DrawRoundWinnerBanner()
    {
        float width = 560f;
        float height = 74f;
        float x = (Screen.width - width) * 0.5f;
        float y = 82f;

        string nextCountdown = $"Siguiente ronda en {Mathf.CeilToInt(intermissionTimeRemaining.Value)}s...";
        GUI.Box(new Rect(x, y, width, height), $"{roundWinnerText.Value}\n{nextCountdown}", bannerStyle);
    }

    private void DrawScoreboard()
    {
        List<PlayerScoreData> sorted = GetSortedScores();

        float width = 560f;
        float rowHeight = 28f;
        float height = 70f + Mathf.Max(1, sorted.Count) * rowHeight;
        float x = (Screen.width - width) * 0.5f;
        float y = isIntermission.Value ? 170f : (Screen.height - height) * 0.5f;

        GUI.Box(new Rect(x, y, width, height), $"TABLA DE PUNTAJES - RONDA {currentRound.Value}");

        float headerY = y + 30f;
        GUI.Label(new Rect(x + 15f, headerY, 180f, 24f), "Jugador", headerStyle);
        GUI.Label(new Rect(x + 200f, headerY, 75f, 24f), "Kills", headerStyle);
        GUI.Label(new Rect(x + 280f, headerY, 75f, 24f), "Deaths", headerStyle);
        GUI.Label(new Rect(x + 360f, headerY, 85f, 24f), "K/D", headerStyle);
        GUI.Label(new Rect(x + 450f, headerY, 95f, 24f), "Ping", headerStyle);

        ulong localId = NetworkManager.Singleton != null ? NetworkManager.Singleton.LocalClientId : ulong.MaxValue;

        for (int i = 0; i < sorted.Count; i++)
        {
            PlayerScoreData p = sorted[i];
            float rowY = headerY + 28f + i * rowHeight;

            float kd = p.Deaths == 0 ? p.Kills : (float)p.Kills / p.Deaths;
            string nameLabel = p.ClientId == localId ? $"{p.PlayerName} (Tú)" : p.PlayerName.ToString();

            GUI.Label(new Rect(x + 15f, rowY, 180f, 24f), nameLabel, cellStyle);
            GUI.Label(new Rect(x + 200f, rowY, 75f, 24f), p.Kills.ToString(), cellStyle);
            GUI.Label(new Rect(x + 280f, rowY, 75f, 24f), p.Deaths.ToString(), cellStyle);
            GUI.Label(new Rect(x + 360f, rowY, 85f, 24f), kd.ToString("0.00"), cellStyle);
            GUI.Label(new Rect(x + 450f, rowY, 95f, 24f), $"{p.PingMs} ms", cellStyle);
        }
    }
}
