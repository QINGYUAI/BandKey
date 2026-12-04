namespace BandKeyService;

public static class PairingProtocol
{
    private const string ChallengeDomain = "bandkey-pair-challenge-v1";
    private const string SuccessDomain = "bandkey-pair-success-v1";

    public static string CreateChallengeTranscript(
        string pairingId,
        string clientNonce,
        string clientPublicKey,
        string serverPublicKey)
    {
        return string.Join(
            "\n",
            ChallengeDomain,
            pairingId.Trim(),
            clientNonce.Trim(),
            clientPublicKey.Trim(),
            serverPublicKey.Trim());
    }

    public static string CreateSuccessTranscript(
        string pairingId,
        string clientNonce,
        string deviceId)
    {
        return string.Join(
            "\n",
            SuccessDomain,
            pairingId.Trim(),
            clientNonce.Trim(),
            deviceId.Trim());
    }
}
