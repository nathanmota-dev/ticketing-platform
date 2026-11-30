namespace ticketing_platform.Services.Security;

/// <summary>
/// Hashes and checks passwords. Behind an interface so services can be tested without real hashing.
/// </summary>
public interface IPasswordHasher
{
    string Hash(string password);

    bool Verify(string password, string hash);
}
