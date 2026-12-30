using SimpleNetAgent.Agents;

namespace SimpleNetAgent.Tests;

public class CalculatorTests
{
    [Theory]
    [InlineData("1 + 2 * 3", 7)]
    [InlineData("(1 + 2) * 3", 9)]
    [InlineData("10 - 4 - 3", 3)]
    [InlineData("7 / 2", 3.5)]
    [InlineData("2 ^ 3 ^ 2", 512)]
    [InlineData("-2 ^ 2", -4)]
    [InlineData("2 ^ -1", 0.5)]
    [InlineData(" 1.5*2 ", 3)]
    public void Evaluates(string expression, double expected) => Assert.Equal(expected, Calculator.Evaluate(expression), 10);

    [Theory]
    [InlineData("")]
    [InlineData("1 +")]
    [InlineData("(1")]
    [InlineData("1 2")]
    [InlineData("abc")]
    public void Rejects_malformed_input(string expression) => Assert.Throws<FormatException>(() => Calculator.Evaluate(expression));

    [Fact]
    public void Rejects_deep_nesting_instead_of_overflowing_the_stack() =>
        Assert.Throws<FormatException>(() => Calculator.Evaluate(new string('(', 100_000)));
}
