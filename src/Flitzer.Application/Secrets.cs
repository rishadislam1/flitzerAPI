using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace Flitzer.Application;

/// <summary>Random tokens that are stored only as their hash.</summary>
public static class Secrets
{
    public static string NewToken() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

    public static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
