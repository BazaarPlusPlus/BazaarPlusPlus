using BazaarPlusPlus.Game.NetworkLatency;
using UnityEngine;
using UnityEngine.Networking;

namespace BazaarPlusPlus.Mobile.Hud;

internal sealed class UnityWebRequestPingHandle : INetworkLatencyPingHandle
{
    private readonly UnityWebRequest _request;
    private readonly UnityWebRequestAsyncOperation _operation;

    private UnityWebRequestPingHandle(
        UnityWebRequest request,
        UnityWebRequestAsyncOperation operation
    )
    {
        _request = request;
        _operation = operation;
    }

    internal static NetworkReachabilityKind ReadNetworkReachability() =>
        Application.internetReachability switch
        {
            NetworkReachability.ReachableViaCarrierDataNetwork => NetworkReachabilityKind.Carrier,
            NetworkReachability.ReachableViaLocalAreaNetwork => NetworkReachabilityKind.LocalArea,
            _ => NetworkReachabilityKind.Offline,
        };

    public static INetworkLatencyPingHandle? Start()
    {
        UnityWebRequest? req = null;
        try
        {
            req = UnityWebRequest.Get(PlayTheBazaarEndpoint.PingUrl);
            if (req == null)
                return null;
            req.timeout = NetworkLatencyPolicy.PingTimeoutSeconds;
            var op = req.SendWebRequest();
            if (op == null)
            {
                req.Dispose();
                return null;
            }
            return new UnityWebRequestPingHandle(req, op);
        }
        catch
        {
            try
            {
                req?.Dispose();
            }
            catch { }
            return null;
        }
    }

    public bool IsDone => ((AsyncOperation)_operation).isDone;
    public int UnityResult => (int)_request.result;
    public long ResponseCode => _request.responseCode;
    public string? Error => _request.error;
    public string? CfRay => _request.GetResponseHeader("cf-ray");

    public void Abort() => _request.Abort();

    public void Dispose() => _request.Dispose();
}
