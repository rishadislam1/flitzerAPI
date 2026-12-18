using Flitzer.Domain;

namespace Flitzer.Application;

internal static class Text
{
    /// <summary>Trimmed, and refused when nothing is left.</summary>
    public static string Required(string value, string name)
    {
        var trimmed = value.Trim();
        return trimmed.Length > 0 ? trimmed : throw new InvalidInputException("blank", $"The {name} must not be blank.");
    }
}
