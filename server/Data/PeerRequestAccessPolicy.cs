namespace Palsys.Server.Data;

public enum PeerConnectionDirection
{
    RequestTutor,
    OfferPeerSupport,
}

public static class PeerRequestAccessPolicy
{
    public const string PeerOfferAlgorithmVersion = "peer-offer";

    public static bool CanBrowseOpenRequests(string role) =>
        role is "student" or "tutor" or "tutee";

    public static PeerConnectionDirection? GetConnectionDirection(
        long requesterUserId,
        long candidateUserId,
        long requestOwnerUserId)
    {
        if (requesterUserId <= 0
            || candidateUserId <= 0
            || requestOwnerUserId <= 0
            || requesterUserId == candidateUserId)
            return null;

        if (requestOwnerUserId == requesterUserId)
            return PeerConnectionDirection.RequestTutor;
        if (requestOwnerUserId == candidateUserId)
            return PeerConnectionDirection.OfferPeerSupport;
        return null;
    }
}
