using System.Security.Cryptography;
using System.Text;
using Flitzer.Application;

namespace Flitzer.Infrastructure;

/// <summary>
/// AES-256-GCM with versioned keys from configuration. The context ties a value to its owner, so
/// a sealed value copied onto another row does not open.
/// </summary>
public class SecretBox : ISecretBox
{
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private readonly Dictionary<string, byte[]> _keys = [];
    private readonly string? _current;

    public SecretBox(MonitorOptions options)
    {
        foreach (var (version, text) in options.SecretKeys)
        {
            var key = Convert.FromBase64String(text);
            _keys[version] = key.Length == 32
                ? key
                : throw new InvalidOperationException($"Monitoring:SecretKeys:{version} must be 32 bytes in base64.");
        }

        _current = string.IsNullOrEmpty(options.SecretKeyVersion) ? null : options.SecretKeyVersion;
        if (_current is not null && !_keys.ContainsKey(_current))
        {
            throw new InvalidOperationException("Monitoring:SecretKeyVersion names no configured key.");
        }
    }

    public bool Available => _current is not null;

    public string Seal(string text, byte[] context)
    {
        var plain = Encoding.UTF8.GetBytes(text);
        var output = new byte[NonceSize + TagSize + plain.Length];
        RandomNumberGenerator.Fill(output.AsSpan(0, NonceSize));
        using var aes = new AesGcm(_keys[_current!], TagSize);
        aes.Encrypt(output.AsSpan(0, NonceSize), plain, output.AsSpan(NonceSize + TagSize),
            output.AsSpan(NonceSize, TagSize), context);
        return $"{_current}:{Convert.ToBase64String(output)}";
    }

    public string? Open(string sealed_, byte[] context)
    {
        var split = sealed_.IndexOf(':');
        if (split < 0 || !_keys.TryGetValue(sealed_[..split], out var key))
        {
            return null;
        }

        var input = Convert.FromBase64String(sealed_[(split + 1)..]);
        var plain = new byte[input.Length - NonceSize - TagSize];
        try
        {
            using var aes = new AesGcm(key, TagSize);
            aes.Decrypt(input.AsSpan(0, NonceSize), input.AsSpan(NonceSize + TagSize),
                input.AsSpan(NonceSize, TagSize), plain, context);
        }
        catch (AuthenticationTagMismatchException)
        {
            return null;
        }

        return Encoding.UTF8.GetString(plain);
    }
}
