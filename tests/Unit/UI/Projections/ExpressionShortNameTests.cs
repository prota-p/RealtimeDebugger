using RealtimeDebugger.UI.Projections;

namespace RealtimeDebugger.Tests.Unit.UI.Projections;

/// <summary>The short name for showing an expression on a row (coding-standards-ui.md「狭い画面の決まり」).</summary>
public sealed class ExpressionShortNameTests
{
    /// <summary>Drops casts (nested ones, a leading `(Type)x`, and type names with an assembly name too). Parentheses that become unnecessary drop as well.</summary>
    [Theory]
    [InlineData("((Game.Laser)w).Heat", "w.Heat")]
    [InlineData("((System.Security.Claims.ClaimsIdentity)principal.Identity).Claims", "principal.Identity.Claims")]
    [InlineData("((System.Collections.Generic.List<System.Security.Claims.Claim>)((System.Security.Claims.ClaimsIdentity)principal.Identity).Claims)[0]", "principal.Identity.Claims[0]")]
    [InlineData("((System.Collections.Generic.List<System.Security.Claims.Claim>)((System.Security.Claims.ClaimsIdentity)principal.Identity).Claims).Count", "principal.Identity.Claims.Count")]
    [InlineData("((\"Game.Laser, Assembly-CSharp\")w).Heat", "w.Heat")]
    [InlineData("(Game.Laser)w", "w")]
    [InlineData("((int[,])grid)[1, 2]", "grid[1, 2]")]
    public void Of_ShouldDropCasts(string expression, string expected)
    {
        Assert.Equal(expected, ExpressionShortName.Of(expression));
    }

    /// <summary>A single name, a short expression, an expression without casts, the arguments of new, and a string index stay as is.</summary>
    [Theory]
    [InlineData("order")]
    [InlineData("ctx.Request.Path")]
    [InlineData("items[0].Name")]
    [InlineData("dict[\"a.(b)\"]")]
    [InlineData("map[new Game.GridKey(1, 2)]")]
    [InlineData("Non-Public members")]
    public void Of_ShouldKeepTheExpression_WhenThereIsNothingToDrop(string expression)
    {
        Assert.Equal(expression, ExpressionShortName.Of(expression));
    }

    /// <summary>If long, keeps the root and the end and drops the middle. The end is added from the back as far as it fits, and an index is one unit with the member just before it.</summary>
    [Theory]
    [InlineData("context.Request.HttpContext.Features.Collection.Revision", "context….Collection.Revision")]
    [InlineData("context.Request.HttpContext.Connection.RemoteIpAddress", "context….RemoteIpAddress")]
    [InlineData("order.Customer.Addresses.Primary.Lines[0].Text", "order….Primary.Lines[0].Text")]
    [InlineData("session.Items.Values.Current.Values[12].Children[3]", "session….Values[12].Children[3]")]
    public void Of_ShouldElideTheMiddle_WhenTheNameIsLong(string expression, string expected)
    {
        Assert.True(expected.Length <= ExpressionShortName.MaxLength);
        Assert.Equal(expected, ExpressionShortName.Of(expression));
    }

    /// <summary>Even if the last one alone exceeds the limit, keeps the root and the last one (the full text if there is no middle to drop).</summary>
    [Theory]
    [InlineData("order.Customer.AVeryLongPropertyNameThatDoesNotFit", "order….AVeryLongPropertyNameThatDoesNotFit")]
    [InlineData("order.AVeryLongPropertyNameThatDoesNotFitAnywhere", "order.AVeryLongPropertyNameThatDoesNotFitAnywhere")]
    public void Of_ShouldKeepTheRootAndTheLastMember_EvenWhenTheyAreLong(string expression, string expected)
    {
        Assert.Equal(expected, ExpressionShortName.Of(expression));
    }
}
