using System.IO.Pipes;
using Winstinct.Core.Files;
using Winstinct.IndexService.Native;

namespace Winstinct.IndexService.Ipc;

/// <summary>Resolves the verified OS user profile prefix for an active named-pipe connection.</summary>
internal interface IClientIdentityResolver
{
    /// <summary>
    /// Returns the verified <c>allowedUserHomePrefix</c> for <paramref name="pipeServer"/>, or null only for
    /// unrestricted <c>LocalSystem</c> callers. Non-system accounts whose profile cannot be resolved fail closed
    /// to an unmatchable profile sentinel under the system <c>Users</c> root so sibling user profiles stay private.
    /// </summary>
    ClientPrivacyScope ResolveClientScope(NamedPipeServerStream pipeServer);
}

internal readonly record struct ClientPrivacyScope(
    string? ClientSid,
    string? AllowedUserHomePrefix,
    string? VerifiedHomeForScoring,
    bool IsUnrestrictedSystem);

internal sealed class Win32ClientIdentityResolver : IClientIdentityResolver
{
    private const string LocalSystemSid = "S-1-5-18";

    public static readonly string FailClosedSentinelProfile = BuildFailClosedSentinelProfile();

    public ClientPrivacyScope ResolveClientScope(NamedPipeServerStream pipeServer)
    {
        if (!Win32PipeSecurity.TryGetConnectedClientSid(pipeServer.SafePipeHandle, out var sid)
            || string.IsNullOrWhiteSpace(sid))
        {
            return new ClientPrivacyScope(
                ClientSid: null,
                AllowedUserHomePrefix: FailClosedSentinelProfile,
                VerifiedHomeForScoring: null,
                IsUnrestrictedSystem: false);
        }

        return ResolveScopeForSid(sid, Win32PipeSecurity.TryResolveProfileImagePath);
    }

    internal delegate bool ProfilePathLookup(string sid, out string? profilePath);

    internal static ClientPrivacyScope ResolveScopeForSid(string sid, ProfilePathLookup profileLookup)
    {
        if (sid.Equals(LocalSystemSid, StringComparison.OrdinalIgnoreCase))
        {
            return new ClientPrivacyScope(
                ClientSid: sid,
                AllowedUserHomePrefix: null,
                VerifiedHomeForScoring: null,
                IsUnrestrictedSystem: true);
        }

        if (profileLookup(sid, out var profilePath) && !string.IsNullOrWhiteSpace(profilePath))
        {
            var normalized = profilePath.TrimEnd('\\', '/');
            return new ClientPrivacyScope(
                ClientSid: sid,
                AllowedUserHomePrefix: normalized,
                VerifiedHomeForScoring: normalized,
                IsUnrestrictedSystem: false);
        }

        return new ClientPrivacyScope(
            ClientSid: sid,
            AllowedUserHomePrefix: FailClosedSentinelProfile,
            VerifiedHomeForScoring: null,
            IsUnrestrictedSystem: false);
    }

    public static FileSearchEnvironment BuildEffectiveEnvironment(IndexPipeRequest request, ClientPrivacyScope scope)
    {
        // Never allow a standard-user client to spoof another user's profile as Home.
        var effectiveHome = scope.IsUnrestrictedSystem
            ? (request.UserHomePath ?? string.Empty)
            : (scope.VerifiedHomeForScoring ?? string.Empty);

        var systemRoots = request.SystemRoots is { Count: > 0 }
            ? request.SystemRoots
            : DefaultSystemRoots;

        var appRoots = request.AppRoots is { Count: > 0 }
            ? request.AppRoots
            : DefaultAppRoots;

        return new FileSearchEnvironment(effectiveHome, systemRoots, appRoots);
    }

    private static readonly IReadOnlyList<string> DefaultSystemRoots = BuildDefaultSystemRoots();
    private static readonly IReadOnlyList<string> DefaultAppRoots = BuildDefaultAppRoots();

    private static IReadOnlyList<string> BuildDefaultSystemRoots()
    {
        var list = new List<string>(2);
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (!string.IsNullOrWhiteSpace(windows)) list.Add(windows);
        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        if (!string.IsNullOrWhiteSpace(programData)) list.Add(programData);
        return list;
    }

    private static IReadOnlyList<string> BuildDefaultAppRoots()
    {
        var list = new List<string>(2);
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (!string.IsNullOrWhiteSpace(pf)) list.Add(pf);
        var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        if (!string.IsNullOrWhiteSpace(pf86) && !pf86.Equals(pf, StringComparison.OrdinalIgnoreCase))
        {
            list.Add(pf86);
        }
        return list;
    }

    private static string BuildFailClosedSentinelProfile()
    {
        var systemDrive = Environment.GetEnvironmentVariable("SystemDrive");
        if (string.IsNullOrWhiteSpace(systemDrive)) systemDrive = "C:";
        return Path.Combine(systemDrive.TrimEnd('\\') + "\\", "Users", "__winstinct_unverified_client__");
    }
}
