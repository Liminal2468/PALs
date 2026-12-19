using Palsys.Server.Data;

namespace Palsys.Server.Tests;

public sealed class PeerRequestAccessPolicyTests
{
    [Theory]
    [InlineData("student", true)]
    [InlineData("tutor", true)]
    [InlineData("tutee", true)]
    [InlineData("developer", false)]
    [InlineData("admin", false)]
    public void OpenRequestsAreAvailableToPeerAccountsOnly(string role, bool expected)
    {
        Assert.Equal(expected, PeerRequestAccessPolicy.CanBrowseOpenRequests(role));
    }

    [Fact]
    public void RequestOwnerCanRequestTutor()
    {
        Assert.Equal(
            PeerConnectionDirection.RequestTutor,
            PeerRequestAccessPolicy.GetConnectionDirection(10, 20, 10));
    }

    [Fact]
    public void AnyPeerCanOfferSupportToAnotherRequestOwner()
    {
        Assert.Equal(
            PeerConnectionDirection.OfferPeerSupport,
            PeerRequestAccessPolicy.GetConnectionDirection(10, 20, 20));
    }

    [Theory]
    [InlineData(10, 10, 10)]
    [InlineData(10, 20, 30)]
    [InlineData(0, 20, 20)]
    [InlineData(10, 0, 20)]
    public void RejectsSelfMatchesAndUnrelatedRequestOwners(
        long requesterUserId,
        long candidateUserId,
        long requestOwnerUserId)
    {
        Assert.Null(PeerRequestAccessPolicy.GetConnectionDirection(
            requesterUserId,
            candidateUserId,
            requestOwnerUserId));
    }
}
