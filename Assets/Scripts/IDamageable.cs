/// <summary>
/// Interfaz común para cualquier objeto que pueda recibir daño
/// (tanto en modo Un Jugador con Target como en Multijugador con NetworkTarget).
/// </summary>
public interface IDamageable
{
    void TakeDamage(float amount);
}
