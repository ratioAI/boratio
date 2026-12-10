using Boratio.Core;
using Microsoft.EntityFrameworkCore;

namespace Boratio.Server.Storage;

public class BoardEntity
{
    public int Id { get; set; }
    public required string Name { get; set; }
    public BoardFormat Format { get; set; }
    public DateTime CreatedUtc { get; set; }

    /// <summary>Actions up to this number are frozen: they live in chunks, not in the Actions table.</summary>
    public long FrozenSeq { get; set; }

    /// <summary>Chunk numbers are never reused, so a chunk can be cached forever.</summary>
    public int NextChunk { get; set; }

    public Guid CreatorId { get; set; }

    /// <summary>Whoever knows this code can become a member. Stored without dashes.</summary>
    public string InviteCode { get; set; } = "";

    /// <summary>When something on the board changed last.</summary>
    public DateTime ChangedUtc { get; set; }

    /// <summary>0 = no preview picture yet; counts up with every new one.</summary>
    public int ThumbVersion { get; set; }
}

public class UserEntity
{
    public Guid Id { get; set; }
    public required string Name { get; set; }

    /// <summary>0 = no profile picture; counts up with every new one.</summary>
    public int AvatarVersion { get; set; }

    /// <summary>Gives access to the profile from any device. Stored without dashes.</summary>
    public required string RecoveryCode { get; set; }

    public DateTime CreatedUtc { get; set; }
}

/// <summary>One signed-in device of a user. Only the hash of the secret in the cookie is stored.</summary>
public class SessionEntity
{
    public int Id { get; set; }
    public Guid UserId { get; set; }
    public required string TokenHash { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime LastSeenUtc { get; set; }
}

public class MemberEntity
{
    public int BoardId { get; set; }
    public Guid UserId { get; set; }
    public DateTime JoinedUtc { get; set; }
}

/// <summary>One live entry of a board's ordered action list. Seq defines the drawing order.</summary>
public class ActionEntity
{
    public long Seq { get; set; }
    public int BoardId { get; set; }

    /// <summary>Id chosen by the client; makes re-sending after a reconnect harmless.</summary>
    public Guid ClientId { get; set; }

    /// <summary>The user who made the action.</summary>
    public Guid AuthorId { get; set; }
    public ActionType Type { get; set; }
    public int Color { get; set; }
    public float Width { get; set; }
    public required byte[] Points { get; set; }

    /// <summary>Taken back by its author; can still be brought back with "redo".</summary>
    public bool Undone { get; set; }

    public DateTime CreatedUtc { get; set; }
}

/// <summary>An immutable block of frozen actions in <see cref="ChunkCodec"/> format.</summary>
public class ChunkEntity
{
    public int Id { get; set; }
    public int BoardId { get; set; }
    public int Number { get; set; }
    public int Count { get; set; }
    public required byte[] Data { get; set; }
}

/// <summary>
/// An uploaded picture file. It belongs to one board and can be placed there exactly once;
/// the file is deleted when its action is gone for good.
/// </summary>
public class ImageEntity
{
    public Guid Id { get; set; }
    public int BoardId { get; set; }
    public Guid UploaderId { get; set; }

    /// <summary>An action refers to this picture.</summary>
    public bool Used { get; set; }

    public DateTime CreatedUtc { get; set; }
}

public class BoratioDb(DbContextOptions<BoratioDb> options) : DbContext(options)
{
    public DbSet<ImageEntity> Images => Set<ImageEntity>();
    public DbSet<BoardEntity> Boards => Set<BoardEntity>();
    public DbSet<ActionEntity> Actions => Set<ActionEntity>();
    public DbSet<ChunkEntity> Chunks => Set<ChunkEntity>();
    public DbSet<UserEntity> Users => Set<UserEntity>();
    public DbSet<SessionEntity> Sessions => Set<SessionEntity>();
    public DbSet<MemberEntity> Members => Set<MemberEntity>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<BoardEntity>(b =>
        {
            b.ToTable("Boards");
            b.Property(x => x.Name).HasMaxLength(80);
            b.Property(x => x.InviteCode).HasMaxLength(16);
            b.HasIndex(x => x.InviteCode).IsUnique();
        });

        model.Entity<UserEntity>(u =>
        {
            u.ToTable("Users");
            u.Property(x => x.Name).HasMaxLength(40);
            u.Property(x => x.RecoveryCode).HasMaxLength(24);
            u.HasIndex(x => x.RecoveryCode).IsUnique();
        });

        model.Entity<SessionEntity>(s =>
        {
            s.ToTable("Sessions");
            s.Property(x => x.TokenHash).HasMaxLength(64);
            s.HasIndex(x => x.TokenHash).IsUnique();
            s.HasOne<UserEntity>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        model.Entity<MemberEntity>(m =>
        {
            m.ToTable("Members");
            m.HasKey(x => new { x.BoardId, x.UserId });
            m.HasIndex(x => x.UserId);
            m.HasOne<BoardEntity>().WithMany().HasForeignKey(x => x.BoardId).OnDelete(DeleteBehavior.Cascade);
            m.HasOne<UserEntity>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        model.Entity<ActionEntity>(a =>
        {
            a.ToTable("Actions");
            a.HasKey(x => x.Seq);
            // AUTOINCREMENT: numbers of deleted rows are never handed out again.
            a.Property(x => x.Seq).ValueGeneratedOnAdd();
            a.HasIndex(x => new { x.BoardId, x.Seq });
            a.HasIndex(x => x.ClientId).IsUnique();
            a.HasOne<BoardEntity>().WithMany().HasForeignKey(x => x.BoardId).OnDelete(DeleteBehavior.Cascade);
        });

        model.Entity<ImageEntity>(i =>
        {
            i.ToTable("Images");
            i.HasIndex(x => x.BoardId);
            i.HasOne<BoardEntity>().WithMany().HasForeignKey(x => x.BoardId).OnDelete(DeleteBehavior.Cascade);
        });

        model.Entity<ChunkEntity>(c =>
        {
            c.ToTable("Chunks");
            c.HasIndex(x => new { x.BoardId, x.Number }).IsUnique();
            c.HasOne<BoardEntity>().WithMany().HasForeignKey(x => x.BoardId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
