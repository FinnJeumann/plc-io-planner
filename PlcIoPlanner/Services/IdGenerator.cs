namespace PlcIoPlanner.Services;

/// <summary>
/// Makes short, stable, unique IDs such as "n-3f9a12bc". IDs are never shown as the
/// main label and never change after creation, so links survive renames and moves.
/// </summary>
public static class IdGenerator
{
    public static string New(string prefix) => $"{prefix}-{Guid.NewGuid().ToString("N")[..8]}";
}
