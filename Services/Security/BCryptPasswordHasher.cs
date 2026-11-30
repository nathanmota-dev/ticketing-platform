namespace ticketing_platform.Services.Security;

/// <summary>
/// <see cref="IPasswordHasher"/> backed by BCrypt. The salt is generated per password and stored in the hash.
/// </summary>
public sealed class BCryptPasswordHasher : IPasswordHasher
{
    private const int WorkFactor = 12;

    public string Hash(string password) => BCrypt.Net.BCrypt.HashPassword(password, WorkFactor);

    public bool Verify(string password, string hash) => BCrypt.Net.BCrypt.Verify(password, hash);
}
