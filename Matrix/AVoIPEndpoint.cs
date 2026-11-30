using AVCoders.Core;

namespace AVCoders.Matrix;

public abstract class AVoIPEndpoint(string name, AVEndpointType deviceType, CommunicationClient communicationClient)
    : SyncStatus(name, deviceType), IHasCommunicationClient
{
    public readonly CommunicationClient CommunicationClient = communicationClient;
    CommunicationClient IHasCommunicationClient.CommunicationClient => CommunicationClient;
    public AddressChangeHandler? PreviewUrlChangeHandlers;
    private string _previewUrl = string.Empty;

    public string PreviewUrl
    {
        get => _previewUrl;
        protected set
        {
            _previewUrl = value;
            PreviewUrlChangeHandlers?.Invoke(value);
        }
    }
}