using AppBureau.Audio;

namespace AppBureau.ViewModels;

/// <summary>Volume général de la sortie par défaut.</summary>
public sealed class MasterChannel : VolumeChannel, IDisposable
{
    private readonly OutputEndpoint _endpoint;

    public MasterChannel(OutputEndpoint endpoint)
    {
        _endpoint = endpoint;
        Sync();
    }

    public string DeviceId => _endpoint.Id;

    protected override float ReadVolume() => _endpoint.Volume;
    protected override void WriteVolume(float value) => _endpoint.Volume = value;
    protected override bool ReadMute() => _endpoint.IsMuted;
    protected override void WriteMute(bool value) => _endpoint.IsMuted = value;
    protected override float ReadPeak() => _endpoint.Peak;

    public void Dispose() => _endpoint.Dispose();
}
