using Palsys.Server.Data;

namespace Palsys.Server.Tests;

public sealed class MatchingScorerTests
{
    [Fact]
    public void WeightedScoreUsesConfiguredWeights()
    {
        var pair = Pair(
            currentProficiency: 2,
            tutorProficiency: 5,
            tuteeGrade: 12,
            tutorGrade: 11,
            tuteeStrand: "STEM",
            tutorStrand: "ABM");

        var result = MatchingScorer.Score(pair, MatchingAlgorithmRegistry.WeightedMultiCriteria);

        Assert.NotNull(result);
        Assert.Equal(35, result.Value, precision: 2);
        Assert.Equal(50, result.Components["proficiencyGap"]);
        Assert.Equal(0, result.Components["strand"]);
        Assert.Equal(0, result.Components["gradeLevel"]);
    }

    [Fact]
    public void WeightedScoreRenormalizesWhenProfileCriteriaAreMissing()
    {
        var pair = Pair(currentProficiency: 2, tutorProficiency: 4, tuteeGrade: null, tutorGrade: null, tuteeStrand: null, tutorStrand: null);

        var result = MatchingScorer.Score(pair, MatchingAlgorithmRegistry.WeightedMultiCriteria);

        Assert.NotNull(result);
        Assert.Equal(75, result.Value, precision: 2);
        Assert.Null(result.Components["strand"]);
        Assert.Null(result.Components["gradeLevel"]);
    }

    [Fact]
    public void WeightedDiscoveryIncludesAndRanksLowerProficiencyTutors()
    {
        var betterMatch = MatchingScorer.Score(
            Pair(currentProficiency: 3, tutorProficiency: 4),
            MatchingAlgorithmRegistry.WeightedDiscovery);
        var lowerProficiencyTutor = MatchingScorer.Score(
            Pair(currentProficiency: 3, tutorProficiency: 2),
            MatchingAlgorithmRegistry.WeightedDiscovery);

        Assert.NotNull(betterMatch);
        Assert.NotNull(lowerProficiencyTutor);
        Assert.True(betterMatch.Value > lowerProficiencyTutor.Value);
    }

    [Fact]
    public void WeightedMultiCriteriaStillRequiresHigherTutorProficiency()
    {
        Assert.Null(MatchingScorer.Score(
            Pair(currentProficiency: 3, tutorProficiency: 3),
            MatchingAlgorithmRegistry.WeightedMultiCriteria));
    }

    [Fact]
    public void ZpdGapRequiresBaselineAndFavorsOneLevelGap()
    {
        var withoutBaseline = Pair(currentProficiency: null, tutorProficiency: 3);
        var oneLevelGap = Pair(currentProficiency: 2, tutorProficiency: 3);

        Assert.Null(MatchingScorer.Score(withoutBaseline, MatchingAlgorithmRegistry.ZpdGap));
        Assert.Equal(100, MatchingScorer.Score(oneLevelGap, MatchingAlgorithmRegistry.ZpdGap)!.Value);
    }

    [Theory]
    [InlineData(3, 3)]
    [InlineData(4, 3)]
    public void NoAlgorithmIncludesSameOrHigherLearnerProficiencyWithoutRanking(
        int currentProficiency,
        int tutorProficiency)
    {
        var result = MatchingScorer.Score(
            Pair(currentProficiency, tutorProficiency),
            MatchingAlgorithmRegistry.NoAlgorithm);

        Assert.NotNull(result);
        Assert.Equal(0, result.Value);
        Assert.Empty(result.Components);
    }

    [Fact]
    public void NoAlgorithmStillRequiresVerifiedTutorSubject()
    {
        var pair = Pair(currentProficiency: 3, tutorProficiency: 3) with
        {
            TutorVerificationStatus = "pending",
        };

        Assert.Null(MatchingScorer.Score(pair, MatchingAlgorithmRegistry.NoAlgorithm));
    }

    [Theory]
    [InlineData("unverified")]
    [InlineData("pending")]
    [InlineData("rejected")]
    public void MatchingRejectsTutorsWithoutVerifiedSubject(string verificationStatus)
    {
        var pair = Pair(currentProficiency: 2, tutorProficiency: 3) with
        {
            TutorVerificationStatus = verificationStatus,
        };

        Assert.Null(MatchingScorer.Score(pair, MatchingAlgorithmRegistry.WeightedMultiCriteria));
    }

    [Fact]
    public void RegistryDefaultsToWeightedDiscoveryAndOnlyAcceptsAvailableAlgorithms()
    {
        var registry = new MatchingAlgorithmRegistry();

        Assert.Equal(MatchingAlgorithmRegistry.WeightedDiscovery, registry.ActiveAlgorithm.Id);
        Assert.False(registry.TrySetActive("min-entropy"));
        Assert.True(registry.TrySetActive(MatchingAlgorithmRegistry.WeightedMultiCriteria));
        Assert.Equal(MatchingAlgorithmRegistry.WeightedMultiCriteria, registry.ActiveAlgorithm.Id);
        Assert.True(registry.TrySetActive(MatchingAlgorithmRegistry.ZpdGap));
        Assert.Equal(MatchingAlgorithmRegistry.ZpdGap, registry.ActiveAlgorithm.Id);
        Assert.True(registry.TrySetActive(MatchingAlgorithmRegistry.NoAlgorithm));
        Assert.Equal(MatchingAlgorithmRegistry.NoAlgorithm, registry.ActiveAlgorithm.Id);
    }

    private static MatchingPair Pair(
        int? currentProficiency,
        int tutorProficiency,
        int? tuteeGrade = 11,
        int? tutorGrade = 12,
        string? tuteeStrand = "STEM",
        string? tutorStrand = "STEM") =>
        new(
            LearningRequestId: 1,
            TuteeUserId: 2,
            TuteeDisplayName: "Learner",
            TuteeGrade: tuteeGrade,
            TuteeStrand: tuteeStrand,
            CurrentProficiency: currentProficiency,
            RequestedHelp: null,
            TutorUserId: 3,
            TutorDisplayName: "Tutor",
            TutorGrade: tutorGrade,
            TutorStrand: tutorStrand,
            TutorProficiency: tutorProficiency,
            TutorVerificationStatus: "verified",
            Subject: "Mathematics");
}
