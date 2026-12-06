using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

namespace Faradid.Web.Authentication;

public sealed class LocalAuthOptions
{
    public bool AllowDirectLogin { get; set; } = true;
    public List<LocalAuthUserConfig> Users { get; set; } = new();
}

public sealed class LocalAuthUserConfig
{
    public string Username { get; set; } = string.Empty;
    public List<string> Aliases { get; set; } = new();
    public string DisplayName { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string Role { get; set; } = "Client";
    /// <summary>
    /// Stored ONLY in untracked server config (appsettings.Production.json / user-secrets / env).
    /// Prefer PBKDF2-SHA256 hash format via PasswordHash; Password is supported for compatibility.
    /// </summary>
    public string? Password { get; set; }
    public string? PasswordHash { get; set; }
    public List<string> PasswordHashes { get; set; } = new();
}

public static class LocalAuthVerifier
{
    public static bool VerifyPassword(LocalAuthUserConfig user, string suppliedPassword)
    {
        if (string.IsNullOrEmpty(suppliedPassword)) return false;

        if (!string.IsNullOrWhiteSpace(user.PasswordHash) &&
            TryVerifyPbkdf2(user.PasswordHash, suppliedPassword))
        {
            return true;
        }

        if (user.PasswordHashes != null)
        {
            foreach (var h in user.PasswordHashes)
            {
                if (!string.IsNullOrWhiteSpace(h) && TryVerifyPbkdf2(h, suppliedPassword))
                {
                    return true;
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(user.Password))
        {
            return ConstantTimeEquals(user.Password, suppliedPassword);
        }

        return false;
    }

    public static bool ConstantTimeEquals(string a, string b)
    {
        var bytesA = Encoding.UTF8.GetBytes(a);
        var bytesB = Encoding.UTF8.GetBytes(b);
        return CryptographicOperations.FixedTimeEquals(bytesA, bytesB);
    }

    private static bool TryVerifyPbkdf2(string encoded, string password)
    {
        // Format: pbkdf2-sha256$<iterations>$<saltBase64>$<hashBase64>
        var parts = encoded.Split('$');
        if (parts.Length != 4 || !parts[0].Equals("pbkdf2-sha256", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!int.TryParse(parts[1], out int iterations) || iterations < 10_000)
        {
            return false;
        }

        try
        {
            var salt = Convert.FromBase64String(parts[2]);
            var expected = Convert.FromBase64String(parts[3]);
            var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
