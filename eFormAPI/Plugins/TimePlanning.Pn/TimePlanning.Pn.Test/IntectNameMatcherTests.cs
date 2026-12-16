#nullable enable
using NUnit.Framework;
using TimePlanning.Pn.Infrastructure.Intect;

namespace TimePlanning.Pn.Test;

/// <summary>
/// Name matching between a worker and the INTECT employments: a suggestion is
/// made only on a unique match after normalising both sides.
/// </summary>
[TestFixture]
public class IntectNameMatcherTests
{
    private static IntectEmployment Emp(int id, string name, bool active = true) => new(id, name, null, active);

    [Test]
    public void ExactName_IsSuggested()
    {
        var match = IntectNameMatcher.Match("Anna Example", [Emp(1, "Anna Example"), Emp(2, "Bo Example")]);
        Assert.That(match.UserEmploymentId, Is.EqualTo(1));
        Assert.That(match.Ambiguous, Is.False);
    }

    [Test]
    public void CaseAndWhitespace_AreIgnored()
    {
        var match = IntectNameMatcher.Match("  anna   EXAMPLE ", [Emp(1, "Anna Example")]);
        Assert.That(match.UserEmploymentId, Is.EqualTo(1));
    }

    [Test]
    public void DanishLetters_MatchTheirTwoLetterSpelling()
    {
        Assert.That(IntectNameMatcher.Match("Søren Ågård", [Emp(5, "Soeren Aagaard")]).UserEmploymentId, Is.EqualTo(5));
        Assert.That(IntectNameMatcher.Match("Soeren Aagaard", [Emp(5, "Søren Ågård")]).UserEmploymentId, Is.EqualTo(5));
        Assert.That(IntectNameMatcher.Match("Ærbø Hansen", [Emp(6, "AErboe Hansen")]).UserEmploymentId, Is.EqualTo(6));
    }

    [Test]
    public void Diacritics_AreRemoved()
    {
        Assert.That(IntectNameMatcher.Match("José", [Emp(7, "Jose")]).UserEmploymentId, Is.EqualTo(7));
        Assert.That(IntectNameMatcher.Match("Jose", [Emp(7, "José")]).UserEmploymentId, Is.EqualTo(7));
    }

    [Test]
    public void TwoEmploymentsWithTheSameName_AreAmbiguous_WithoutSuggestion()
    {
        var match = IntectNameMatcher.Match("Anna Example", [Emp(1, "Anna Example"), Emp(2, "anna  example")]);
        Assert.That(match.Ambiguous, Is.True);
        Assert.That(match.UserEmploymentId, Is.Null);
    }

    [Test]
    public void NoMatch_ReturnsNothing()
    {
        var match = IntectNameMatcher.Match("Carl Nobody", [Emp(1, "Anna Example")]);
        Assert.That(match.UserEmploymentId, Is.Null);
        Assert.That(match.Ambiguous, Is.False);
    }

    [Test]
    public void InactiveEmployments_AreNeverSuggested()
    {
        var match = IntectNameMatcher.Match("Anna Example", [Emp(1, "Anna Example", active: false)]);
        Assert.That(match.UserEmploymentId, Is.Null);
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("   ")]
    public void BlankWorkerName_NeverMatches(string? name)
    {
        var match = IntectNameMatcher.Match(name, [Emp(1, ""), Emp(2, " ")]);
        Assert.That(match.UserEmploymentId, Is.Null);
        Assert.That(match.Ambiguous, Is.False);
    }

    [Test]
    public void DecomposedDanishLetters_MatchLikeComposedOnes()
    {
        // "Ågård" with the rings as combining marks (NFD), as some keyboards and imports produce it.
        var decomposed = "A\u030Ag\u0061\u030Ard";
        Assert.That(decomposed, Is.Not.EqualTo("Ågård"));
        Assert.That(IntectNameMatcher.Normalize(decomposed), Is.EqualTo("aagaard"));
        Assert.That(IntectNameMatcher.Match(decomposed, [Emp(8, "Aagaard")]).UserEmploymentId, Is.EqualTo(8));
    }
}
