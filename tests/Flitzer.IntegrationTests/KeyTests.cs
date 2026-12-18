using System.Security.Cryptography;
using Flitzer.Infrastructure;

namespace Flitzer.IntegrationTests;

public class KeyTests
{
    private static void Load(string value) =>
        new JwtKeys(new JwtOptions { PrivateKeyPem = value }, TimeProvider.System).Dispose();

    [Fact]
    public void Reads_a_key_however_it_was_pasted()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var pem = key.ExportPkcs8PrivateKeyPem();
        var line = Convert.ToBase64String(key.ExportPkcs8PrivateKey());

        foreach (var value in new[]
                 {
                     pem, key.ExportECPrivateKeyPem(), pem.Replace("\n", "\\n"), pem.Replace("\n", " "),
                     $"\"{pem}\"", line, $" {line}\n",
                 })
        {
            Load(value);
        }
    }

    [Fact]
    public void Refuses_anything_else_without_repeating_it()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        foreach (var value in new[] { "Zm9vYmFyc2VjcmV0", "not a key!", key.ExportSubjectPublicKeyInfoPem(), other.ExportPkcs8PrivateKeyPem() })
        {
            var error = Assert.Throws<InvalidOperationException>(() => Load(value));
            Assert.DoesNotContain(value[..8], error.Message);
        }
    }
}
