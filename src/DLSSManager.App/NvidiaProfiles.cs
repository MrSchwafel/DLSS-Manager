using static DLSSManager.Core.LocalizationService;
using System.IO;
using System.Runtime.InteropServices;

namespace DLSSManager.App;

internal sealed record DlssDrsOverrides(
    uint SrPreset = 0,
    uint SrQuality = 0,
    uint RrPreset = 0,
    uint MfgCount = 0)
{
    public bool HasAnyOverride => SrPreset != 0 || SrQuality != 0 || RrPreset != 0 || MfgCount != 0;
}

internal static class NvidiaProfiles
{
    private const uint Override = 0x10E41E01;
    private const uint Preset = 0x10E41DF3;
    private const uint SrQualityOverride = 0x10E41DF7;
    private const uint RrOverride = 0x10E41E02;
    private const uint RrPresetSetting = 0x10E41DF4;
    private const uint FgOverride = 0x10E41E03;
    private const uint MfgCountSetting = 0x10E41DF6;
    private const int SettingNotFound = -160;
    private const int ExecutableNotFound = -166;

    [DllImport("nvapi64.dll", EntryPoint = "nvapi_QueryInterface", CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint Query(uint id);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int DriverCall();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int SessionStart(out nint session);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int SessionCall(nint session);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int FindApplication(nint session,
        [MarshalAs(UnmanagedType.LPWStr)] string executable, out nint profile, ref ApplicationInfo application);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int GetSetting(nint session, nint profile, uint id, ref Setting value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int SetSetting(nint session, nint profile, ref Setting value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int DeleteSetting(nint session, nint profile, uint id);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int GetProfileInfo(nint session, nint profile, ref ProfileInfo info);

    // NVIDIA nvapi.h: NVDRS_APPLICATION_V4, NVDRS_PROFILE_V1, and NVDRS_SETTING_V1, 4-byte packing.
    [StructLayout(LayoutKind.Explicit, Pack = 4, Size = 20492)]
    private struct ApplicationInfo
    {
        [FieldOffset(0)] public uint Version;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 4)]
    private struct ProfileInfo
    {
        public uint Version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 2048)]
        public string ProfileName;
        public uint GpuSupport;
        public uint IsPredefined;
        public uint NumOfApps;
        public uint NumOfSettings;
    }

    [StructLayout(LayoutKind.Explicit, Pack = 4, Size = 12320)]
    private struct Setting
    {
        [FieldOffset(0)] public uint Version;
        [FieldOffset(4100)] public uint Id;
        [FieldOffset(4108)] public uint Location;
        [FieldOffset(8220)] public uint CurrentValue;
    }

    public static LocalizedText AccessStatus()
    {
        try { _ = Read("DLSSManager.App.exe"); }
        catch (IOException) { return LocalizedText.Message("NvidiaProfiles.NVIDIADRSUnavailable"); }
        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        return new System.Security.Principal.WindowsPrincipal(identity).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator)
            ? LocalizedText.Message("NvidiaProfiles.NVIDIADRSReady") : LocalizedText.Message("NvidiaProfiles.NVIDIADRSAdminRequired");
    }

    public static string? ResolveProfileName(string executablePath) =>
        string.IsNullOrWhiteSpace(executablePath) ? null
        : ResolveProfileNames([executablePath]).GetValueOrDefault(executablePath);

    public static IReadOnlyDictionary<string, string> ResolveProfileNames(IEnumerable<string> executablePaths)
    {
        var results = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var unique = executablePaths.Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (unique.Length == 0) return results;

        try
        {
            if (Resolve<DriverCall>(0x0150e828)() != 0) return results;
            try
            {
                if (Resolve<SessionStart>(0x0694d52e)(out var session) != 0) return results;
                try
                {
                    if (Resolve<SessionCall>(0x375dbd6b)(session) != 0) return results;
                    var findApp = Resolve<FindApplication>(0xeee566b2);
                    var getProfileInfo = Resolve<GetProfileInfo>(0x61cd6fd6);
                    var profileVersion = (uint)Marshal.SizeOf<ProfileInfo>() | (1u << 16);

                    foreach (var exePath in unique)
                    {
                        foreach (var candidate in ApplicationLookupNames(exePath))
                        {
                            var application = new ApplicationInfo { Version = 20492 | (4u << 16) };
                            var status = findApp(session, candidate, out var profile, ref application);
                            if (status != 0) continue;

                            var info = new ProfileInfo { Version = profileVersion };
                            if (getProfileInfo(session, profile, ref info) == 0 &&
                                info.IsPredefined != 0 &&
                                !string.IsNullOrWhiteSpace(info.ProfileName))
                            {
                                results[exePath] = info.ProfileName.Trim();
                                break;
                            }
                        }
                    }
                }
                finally { Resolve<SessionCall>(0xdad9cff8)(session); }
            }
            finally { Resolve<DriverCall>(0xd22bdd7e)(); }
        }
        catch (Exception e) when (e is IOException or DllNotFoundException or EntryPointNotFoundException or ExternalException)
        {
            return results;
        }
        return results;
    }

    private static IEnumerable<string> ApplicationLookupNames(string executablePath)
    {
        var fileName = Path.GetFileName(executablePath);
        if (string.IsNullOrWhiteSpace(fileName)) yield break;
        yield return fileName;

        var parts = executablePath.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 2) yield return $"{parts[^2]}/{parts[^1]}";
        if (parts.Length >= 3) yield return $"{parts[^3]}/{parts[^2]}/{parts[^1]}";
    }

    public static uint? Read(string executable) => WithProfile(executable, (session, profile) =>
    {
        if (ReadSetting(session, profile, Override)?.CurrentValue != 1) return 0u;
        return ReadSetting(session, profile, Preset)?.CurrentValue ?? 0;
    });

    public static void Write(string executable, uint preset)
    {
        if (preset > 15 && preset != 0x00ffffff) throw new ArgumentOutOfRangeException(nameof(preset));
        if (WithProfile(executable, (session, profile) =>
        {
            if (preset == 0)
            {
                Reset(Override);
                Reset(Preset);
            }
            else
            {
                Set(Override, 1);
                Set(Preset, preset);
            }
            Require(Resolve<SessionCall>(0xfcbc7e14)(session));
            return preset;

            void Set(uint id, uint value)
            {
                var setting = EmptySetting();
                setting.Id = id;
                setting.CurrentValue = value;
                Require(Resolve<SetSetting>(0x577dd202)(session, profile, ref setting));
            }

            void Reset(uint id)
            {
                if (ReadSetting(session, profile, id) is not { Location: 0 }) return;
                var status = Resolve<DeleteSetting>(0xe4a26362)(session, profile, id);
                if (status != SettingNotFound) Require(status);
            }
        }) is null)
            throw new IOException(GetText("NvidiaProfiles.NoNVIDIAApplicationProfileWasFoundFor"));
    }

    public static DlssDrsOverrides? ReadDlssOverrides(string executable) => WithProfileObject(executable, (session, profile) =>
    {
        var srPreset = ReadSetting(session, profile, Override)?.CurrentValue == 1
            ? ReadSetting(session, profile, Preset)?.CurrentValue ?? 0u : 0u;
        var srQuality = ReadSetting(session, profile, SrQualityOverride)?.CurrentValue ?? 0u;
        var rrPreset = ReadSetting(session, profile, RrOverride)?.CurrentValue == 1
            ? ReadSetting(session, profile, RrPresetSetting)?.CurrentValue ?? 0u : 0u;
        var mfgCount = ReadSetting(session, profile, FgOverride)?.CurrentValue == 1
            ? ReadSetting(session, profile, MfgCountSetting)?.CurrentValue ?? 0u : 0u;
        return new DlssDrsOverrides(srPreset, srQuality, rrPreset, mfgCount);
    });

    public static void WriteDlssOverrides(string executable, DlssDrsOverrides overrides)
    {
        if (overrides.SrPreset > 15 && overrides.SrPreset != 0x00ffffff)
            throw new ArgumentOutOfRangeException(nameof(overrides), "Invalid SR preset.");
        if (overrides.RrPreset > 15 && overrides.RrPreset != 0x00ffffff)
            throw new ArgumentOutOfRangeException(nameof(overrides), "Invalid RR preset.");
        if (overrides.SrQuality > 5)
            throw new ArgumentOutOfRangeException(nameof(overrides), "Invalid SR quality override.");
        if (overrides.MfgCount > 3)
            throw new ArgumentOutOfRangeException(nameof(overrides), "Invalid MFG count.");

        if (WithProfile(executable, (session, profile) =>
        {
            if (overrides.SrPreset == 0) { Reset(Override); Reset(Preset); }
            else { Set(Override, 1); Set(Preset, overrides.SrPreset); }

            if (overrides.SrQuality == 0) Reset(SrQualityOverride);
            else Set(SrQualityOverride, overrides.SrQuality);

            if (overrides.RrPreset == 0) { Reset(RrOverride); Reset(RrPresetSetting); }
            else { Set(RrOverride, 1); Set(RrPresetSetting, overrides.RrPreset); }

            if (overrides.MfgCount == 0) { Reset(FgOverride); Reset(MfgCountSetting); }
            else { Set(FgOverride, 1); Set(MfgCountSetting, overrides.MfgCount); }

            Require(Resolve<SessionCall>(0xfcbc7e14)(session));
            return 1u;

            void Set(uint id, uint value)
            {
                var setting = EmptySetting();
                setting.Id = id;
                setting.CurrentValue = value;
                Require(Resolve<SetSetting>(0x577dd202)(session, profile, ref setting));
            }

            void Reset(uint id)
            {
                if (ReadSetting(session, profile, id) is not { Location: 0 }) return;
                var status = Resolve<DeleteSetting>(0xe4a26362)(session, profile, id);
                if (status != SettingNotFound) Require(status);
            }
        }) is null)
            throw new IOException(GetText("NvidiaProfiles.NoNVIDIAApplicationProfileWasFoundFor"));
    }

    public static void ResetDlssOverrides(string executable) =>
        WriteDlssOverrides(executable, new DlssDrsOverrides());

    private static uint? WithProfile(string executable, Func<nint, nint, uint> action)
    {
        var boxed = WithProfileObject(executable, (s, p) => (object)action(s, p));
        return boxed is uint v ? v : null;
    }

    private static T? WithProfileObject<T>(string executable, Func<nint, nint, T> action) where T : class
    {
        try
        {
            Require(Resolve<DriverCall>(0x0150e828)());
            try
            {
                Require(Resolve<SessionStart>(0x0694d52e)(out var session));
                try
                {
                    Require(Resolve<SessionCall>(0x375dbd6b)(session));
                    var application = new ApplicationInfo { Version = 20492 | (4u << 16) };
                    var status = Resolve<FindApplication>(0xeee566b2)(session, executable, out var profile, ref application);
                    if (status == ExecutableNotFound) return null;
                    Require(status);
                    return action(session, profile);
                }
                finally { Resolve<SessionCall>(0xdad9cff8)(session); }
            }
            finally { Resolve<DriverCall>(0xd22bdd7e)(); }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            throw new IOException(GetText("NvidiaProfiles.TheNVIDIADriverWithNVAPIIsUnavailable"), e);
        }
    }

    private static Setting? ReadSetting(nint session, nint profile, uint id)
    {
        var setting = EmptySetting();
        var status = Resolve<GetSetting>(0x73bf8338)(session, profile, id, ref setting);
        if (status == SettingNotFound) return null;
        Require(status);
        return setting;
    }

    private static Setting EmptySetting() => new() { Version = 12320 | (1u << 16) };

    private static T Resolve<T>(uint id) where T : Delegate
    {
        var fn = Query(id);
        if (fn == 0) throw new IOException(GetText("NvidiaProfiles.TheNVIDIADriverDoesNotSupportThe"));
        return Marshal.GetDelegateForFunctionPointer<T>(fn);
    }

    private static void Require(int status)
    {
        if (status != 0) throw new IOException(GetText("NvidiaProfiles.NVIDIAProfileAccessFailedNVAPI", status));
    }
}
