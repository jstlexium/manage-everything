using System.Runtime.InteropServices;

namespace AppBureau.Audio;

public sealed record OutputDevice(string Id, string Name);

/// <summary>Sortie audio ouverte : volume général, sourdine et niveau crête.</summary>
public sealed class OutputEndpoint : IDisposable
{
    private static Guid _context = Guid.Empty;
    private readonly IMMDevice _device;
    private readonly IAudioEndpointVolume _volume;
    private readonly IAudioMeterInformation _meter;

    internal OutputEndpoint(IMMDevice device)
    {
        _device = device;
        var iid = NativeMethods.IidAudioEndpointVolume;
        _volume = (IAudioEndpointVolume)device.Activate(ref iid, NativeMethods.ClsCtxAll, IntPtr.Zero);
        iid = NativeMethods.IidAudioMeterInformation;
        _meter = (IAudioMeterInformation)device.Activate(ref iid, NativeMethods.ClsCtxAll, IntPtr.Zero);
        Id = device.GetId();
    }

    public string Id { get; }

    public float Volume
    {
        get => _volume.GetMasterVolumeLevelScalar();
        set => _volume.SetMasterVolumeLevelScalar(Math.Clamp(value, 0f, 1f), ref _context);
    }

    public bool IsMuted
    {
        get => _volume.GetMute();
        set => _volume.SetMute(value, ref _context);
    }

    public float Peak => _meter.GetPeakValue();

    public void Dispose()
    {
        Marshal.ReleaseComObject(_meter);
        Marshal.ReleaseComObject(_volume);
        Marshal.ReleaseComObject(_device);
    }
}

/// <summary>Session audio d'une application sur une sortie donnée.</summary>
public sealed class AudioSession
{
    private static Guid _context = Guid.Empty;
    private readonly object _com;

    internal AudioSession(object com, string instanceId)
    {
        _com = com;
        InstanceId = instanceId;
        var control = (IAudioSessionControl2)com;
        ProcessId = control.GetProcessId();
        IsSystemSounds = control.IsSystemSoundsSession() == 0;
        try { DisplayName = control.GetDisplayName(); } catch (COMException) { }
    }

    public string InstanceId { get; }
    public uint ProcessId { get; }
    public bool IsSystemSounds { get; }
    public string? DisplayName { get; }

    internal bool IsExpired => ((IAudioSessionControl2)_com).GetState() == SessionStates.Expired;

    public float Volume
    {
        get => ((ISimpleAudioVolume)_com).GetMasterVolume();
        set => ((ISimpleAudioVolume)_com).SetMasterVolume(Math.Clamp(value, 0f, 1f), ref _context);
    }

    public bool IsMuted
    {
        get => ((ISimpleAudioVolume)_com).GetMute();
        set => ((ISimpleAudioVolume)_com).SetMute(value, ref _context);
    }

    public float Peak => ((IAudioMeterInformation)_com).GetPeakValue();

    internal void Release() => Marshal.ReleaseComObject(_com);
}

/// <summary>
/// Accès au son de Windows : sorties, sortie par défaut, sessions de toutes les sorties actives.
/// À utiliser depuis un seul thread (le thread UI).
/// </summary>
public sealed class AudioService : IDisposable
{
    private readonly IMMDeviceEnumerator _enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
    private readonly Dictionary<string, (IMMDevice Device, IAudioSessionManager2 Manager)> _managers = new();
    private readonly Dictionary<string, AudioSession> _sessions = new();

    public IReadOnlyList<OutputDevice> GetOutputs()
    {
        var result = new List<OutputDevice>();
        var collection = _enumerator.EnumAudioEndpoints(EDataFlow.Render, DeviceStates.Active);
        try
        {
            var count = collection.GetCount();
            for (uint i = 0; i < count; i++)
            {
                var device = collection.Item(i);
                try { result.Add(new OutputDevice(device.GetId(), GetFriendlyName(device))); }
                finally { Marshal.ReleaseComObject(device); }
            }
        }
        finally
        {
            Marshal.ReleaseComObject(collection);
        }
        return result;
    }

    public string? GetDefaultOutputId()
    {
        try
        {
            var device = _enumerator.GetDefaultAudioEndpoint(EDataFlow.Render, ERole.Multimedia);
            try { return device.GetId(); }
            finally { Marshal.ReleaseComObject(device); }
        }
        catch (COMException)
        {
            return null; // Aucune sortie active.
        }
    }

    public OutputEndpoint? OpenDefaultOutput()
    {
        try { return new OutputEndpoint(_enumerator.GetDefaultAudioEndpoint(EDataFlow.Render, ERole.Multimedia)); }
        catch (COMException) { return null; }
    }

    /// <summary>Fait de cette sortie la sortie par défaut, pour les trois rôles Windows.</summary>
    public void SetDefaultOutput(string deviceId)
    {
        var policy = (IPolicyConfig)new PolicyConfigComObject();
        try
        {
            foreach (var role in new[] { ERole.Console, ERole.Multimedia, ERole.Communications })
                Marshal.ThrowExceptionForHR(policy.SetDefaultEndpoint(deviceId, role));
        }
        finally
        {
            Marshal.ReleaseComObject(policy);
        }
    }

    /// <summary>
    /// Relit les sessions de toutes les sorties actives. Les sessions déjà connues gardent
    /// le même objet ; les sessions disparues sont libérées.
    /// </summary>
    public IReadOnlyCollection<AudioSession> RefreshSessions(IReadOnlyList<OutputDevice> outputs)
    {
        SyncManagers(outputs);

        var seen = new HashSet<string>();
        foreach (var (_, manager) in _managers.Values)
        {
            IAudioSessionEnumerator sessions;
            try { sessions = manager.GetSessionEnumerator(); }
            catch (COMException) { continue; }

            try
            {
                var count = sessions.GetCount();
                for (var i = 0; i < count; i++)
                {
                    var com = sessions.GetSession(i);
                    var control = (IAudioSessionControl2)com;
                    string id;
                    try
                    {
                        if (control.GetState() == SessionStates.Expired)
                        {
                            Marshal.ReleaseComObject(com);
                            continue;
                        }
                        id = control.GetSessionInstanceIdentifier();
                    }
                    catch (COMException)
                    {
                        Marshal.ReleaseComObject(com);
                        continue;
                    }

                    seen.Add(id);
                    if (_sessions.ContainsKey(id))
                        Marshal.ReleaseComObject(com); // Déjà suivie : on garde l'objet existant.
                    else
                        _sessions[id] = new AudioSession(com, id);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(sessions);
            }
        }

        foreach (var id in _sessions.Keys.Where(id => !seen.Contains(id)).ToList())
        {
            _sessions[id].Release();
            _sessions.Remove(id);
        }

        return _sessions.Values;
    }

    private void SyncManagers(IReadOnlyList<OutputDevice> outputs)
    {
        var wanted = outputs.Select(o => o.Id).ToHashSet();

        foreach (var id in _managers.Keys.Where(id => !wanted.Contains(id)).ToList())
        {
            ReleaseManager(_managers[id]);
            _managers.Remove(id);
        }

        foreach (var id in wanted.Where(id => !_managers.ContainsKey(id)))
        {
            try
            {
                var device = _enumerator.GetDevice(id);
                var iid = NativeMethods.IidAudioSessionManager2;
                var manager = (IAudioSessionManager2)device.Activate(ref iid, NativeMethods.ClsCtxAll, IntPtr.Zero);
                _managers[id] = (device, manager);
            }
            catch (COMException)
            {
                // Sortie débranchée entre deux lectures : elle sera reprise au prochain passage.
            }
        }
    }

    private static string GetFriendlyName(IMMDevice device)
    {
        var store = device.OpenPropertyStore(NativeMethods.StgmRead);
        try
        {
            var key = NativeMethods.DeviceFriendlyName;
            store.GetValue(ref key, out var value);
            try
            {
                const ushort VtLpwstr = 31;
                return value.VarType == VtLpwstr
                    ? Marshal.PtrToStringUni(value.Value) ?? Loc.T("Sortie audio")
                    : Loc.T("Sortie audio");
            }
            finally
            {
                NativeMethods.PropVariantClear(ref value);
            }
        }
        finally
        {
            Marshal.ReleaseComObject(store);
        }
    }

    private static void ReleaseManager((IMMDevice Device, IAudioSessionManager2 Manager) entry)
    {
        Marshal.ReleaseComObject(entry.Manager);
        Marshal.ReleaseComObject(entry.Device);
    }

    public void Dispose()
    {
        foreach (var session in _sessions.Values)
            session.Release();
        _sessions.Clear();

        foreach (var entry in _managers.Values)
            ReleaseManager(entry);
        _managers.Clear();

        Marshal.ReleaseComObject(_enumerator);
    }
}
