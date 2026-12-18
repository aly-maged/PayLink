using PayLink.Api.Security;

namespace PayLink.Api.Tests.Security;

public class PasswordHasherTests
{
    [Fact]
    public void Hash_IsNotThePlaintext_AndIsSalted()
    {
        var first = PasswordHasher.Hash("Correct-horse-1", 1000);
        var second = PasswordHasher.Hash("Correct-horse-1", 1000);
        Assert.DoesNotContain("Correct-horse-1", first);
        Assert.NotEqual(first, second);
    }

    [Fact]
    public void Verify_AcceptsTheRightPassword_AndRejectsOthers()
    {
        var hash = PasswordHasher.Hash("Correct-horse-1", 1000);
        Assert.True(PasswordHasher.Verify("Correct-horse-1", hash));
        Assert.False(PasswordHasher.Verify("Correct-horse-2", hash));
        Assert.False(PasswordHasher.Verify("x", null));
        Assert.False(PasswordHasher.Verify("x", "garbage"));
        Assert.False(PasswordHasher.Verify("x", "pbkdf2-sha256$1$!!$!!"));
    }

    [Fact]
    public void DefaultHash_UsesTheStrongIterationCount() =>
        Assert.StartsWith("pbkdf2-sha256$210000$", PasswordHasher.Hash("Abcdefghij1"));

    [Theory]
    [InlineData("Ab1", false)]
    [InlineData("abcdefghijkl", false)]
    [InlineData("1234567890123", false)]
    [InlineData("Abcdefghij1", true)]
    public void Policy_RequiresLengthLetterAndDigit(string password, bool valid) =>
        Assert.Equal(valid, PasswordHasher.Validate(password) is null);

    [Fact]
    public void TemporaryPasswords_SatisfyThePolicy_AndAreUnique()
    {
        var passwords = Enumerable.Range(0, 200).Select(_ => PasswordHasher.GenerateTemporary()).ToList();
        Assert.All(passwords, p => Assert.Null(PasswordHasher.Validate(p)));
        Assert.Equal(200, passwords.Distinct().Count());
    }
}
