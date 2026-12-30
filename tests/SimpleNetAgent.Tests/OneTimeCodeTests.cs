using SimpleNetAgent.Auth;

namespace SimpleNetAgent.Tests;

public class OneTimeCodeTests
{
    private static readonly byte[] Secret = "12345678901234567890"u8.ToArray();

    [Theory] // From RFC 6238, appendix B, of which apps show the last six digits.
    [InlineData(59, "287082")]
    [InlineData(1111111109, "081804")]
    [InlineData(1234567890, "005924")]
    [InlineData(20000000000, "353130")]
    public void Codes_match_the_standard(long seconds, string expected) =>
        Assert.Equal(expected, OneTimeCode.For(Secret, OneTimeCode.StepAt(DateTimeOffset.FromUnixTimeSeconds(seconds))));

    [Theory]
    [InlineData(-60, false)]
    [InlineData(-30, true)]
    [InlineData(0, true)]
    [InlineData(30, true)]
    [InlineData(60, false)]
    public void The_clock_may_be_off_by_one_step(int seconds, bool accepted)
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1111111109);
        var step = OneTimeCode.StepAt(now.AddSeconds(seconds));
        Assert.Equal(accepted ? step : null, OneTimeCode.FindStep(Secret, OneTimeCode.For(Secret, step), now));
    }

    [Theory] // From RFC 4648, without the padding.
    [InlineData("f", "MY")]
    [InlineData("fooba", "MZXW6YTB")]
    [InlineData("foobar", "MZXW6YTBOI")]
    public void Base32_matches_the_standard(string text, string expected) =>
        Assert.Equal(expected, OneTimeCode.ToBase32(System.Text.Encoding.ASCII.GetBytes(text)));
}
