using RemoteDesktops.Services;

namespace RemoteDesktops.Tests;

public class EncryptionServiceTests
{
    [Theory]
    [InlineData("p@ssw0rd")]
    [InlineData("pässwörd with spaces and ünïcödé ✓")]
    public void Encrypt_then_decrypt_returns_the_original(string password)
    {
        string cipher = EncryptionService.Encrypt(password);

        Assert.NotEqual(password, cipher);
        Assert.True(EncryptionService.TryDecrypt(cipher, out string plain));
        Assert.Equal(password, plain);
    }

    [Fact]
    public void Encrypting_an_empty_password_stores_nothing()
    {
        Assert.Equal(string.Empty, EncryptionService.Encrypt(string.Empty));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not base64 !!")]
    [InlineData("AAAAAAAAAAAAAAAA")] // valid base64, not DPAPI data
    public void Undecryptable_values_report_failure_instead_of_an_empty_password(string? cipher)
    {
        Assert.False(EncryptionService.TryDecrypt(cipher, out string plain));
        Assert.Equal(string.Empty, plain);
    }

    [Fact]
    public void Tampered_ciphertext_fails_to_decrypt()
    {
        byte[] bytes = Convert.FromBase64String(EncryptionService.Encrypt("secret"));
        bytes[^1] ^= 0xFF;

        Assert.False(EncryptionService.TryDecrypt(Convert.ToBase64String(bytes), out _));
    }
}
