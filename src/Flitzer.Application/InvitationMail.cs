using System.Globalization;
using System.Text.RegularExpressions;

namespace Flitzer.Application;

/// <summary>The invitation email, in plain text.</summary>
public static partial class InvitationMail
{
    private const string Download = "https://github.com/rishadislam1/flitzer/releases/latest";

    public static (string Subject, string Body) Write(
        string inviter, string workspace, string address, string token, DateTimeOffset expires)
    {
        var who = Plain(inviter, "Someone");
        var where = Plain(workspace, "a workspace");
        return (
            $"{who} invited you to {where} on Flitzer",
            $"""
             {who} invited you to the workspace "{where}" on Flitzer, a desktop API client.

             1. Install Flitzer: {Download}
             2. Open Team and create an account with this address: {address}
             3. Choose Join and paste this invitation code:

             {token}

             The code works once, only for this address, until {expires.ToString("d MMMM yyyy", CultureInfo.InvariantCulture)}.
             If you did not expect this invitation, ignore this message.
             """);
    }

    /// <summary>
    /// Names are typed by whoever invites, so links are taken out of them: the email must not be
    /// usable to send people elsewhere.
    /// </summary>
    private static string Plain(string value, string fallback)
    {
        var text = new string([.. value.Select(c => char.IsControl(c) ? ' ' : c)]);
        text = string.Join(' ', Links().Replace(text, " ").Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (text.Length > 60)
        {
            text = text[..60].TrimEnd() + "…";
        }

        return text.Length == 0 ? fallback : text;
    }

    [GeneratedRegex(@"\S*(://|www\.|@)\S*|\S+\.\p{L}{2,}(/\S*)?")]
    private static partial Regex Links();
}
