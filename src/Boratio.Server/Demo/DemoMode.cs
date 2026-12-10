namespace Boratio.Server.Demo;

/// <summary>
/// The public demo ("Boratio:Demo"): strangers may try the app, so nothing can be uploaded and
/// the number of profiles and boards is limited. Its data is meant to be thrown away regularly.
/// </summary>
public sealed class DemoMode(IConfiguration config)
{
    public const int MaxUsers = 200;
    public const int MaxBoardsPerUser = 3;

    public bool Enabled { get; } = config.GetValue("Boratio:Demo", false);
}
