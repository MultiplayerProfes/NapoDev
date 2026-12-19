/// <summary>
/// Estado compartido y ligero para pausar los controles del FPS (movimiento, cámara y disparo)
/// mientras el jugador está escribiendo en el chat.
/// </summary>
public static class GameInputState
{
    public static bool IsTypingInChat = false;
    public static string LocalPlayerName = "Jugador";
}
