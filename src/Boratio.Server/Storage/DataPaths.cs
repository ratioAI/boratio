namespace Boratio.Server.Storage;

/// <summary>
/// Everything the server persists lives below one directory (database, profile pictures,
/// board previews, pictures on boards), so moving to another machine is a matter of copying that directory.
/// Configured via "Boratio:DataDir" (environment variable: Boratio__DataDir).
/// </summary>
public sealed class DataPaths
{
    public DataPaths(IConfiguration config, IHostEnvironment env)
    {
        var configured = config["Boratio:DataDir"];
        if (string.IsNullOrWhiteSpace(configured)) configured = "data";

        Root = Path.GetFullPath(configured, env.ContentRootPath);
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(Avatars);
        Directory.CreateDirectory(Thumbnails);
        Directory.CreateDirectory(Images);
    }

    public string Root { get; }
    public string Database => Path.Combine(Root, "boratio.db");
    public string Avatars => Path.Combine(Root, "avatars");
    public string Thumbnails => Path.Combine(Root, "thumbnails");

    public string Avatar(Guid userId) => Path.Combine(Avatars, userId.ToString("N") + ".jpg");
    public string Thumbnail(int boardId) => Path.Combine(Thumbnails, boardId + ".png");

    /// <summary>Pictures placed on boards: one folder per board.</summary>
    public string Images => Path.Combine(Root, "images");
    public string BoardImages(int boardId) => Path.Combine(Images, boardId.ToString());
    public string Image(int boardId, Guid imageId) => Path.Combine(BoardImages(boardId), imageId.ToString("N") + ".jpg");
}
