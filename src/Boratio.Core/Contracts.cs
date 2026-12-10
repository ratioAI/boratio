namespace Boratio.Core;

// What server and app exchange over the web API (JSON, camelCase).

/// <summary>What the app has to know before anybody is signed in.</summary>
public sealed record ServerInfo(bool AccessCodeRequired, bool Demo);

/// <summary>A started demo: the guest profile and the board to open.</summary>
public sealed record DemoStart(MeDto Me, int BoardId);

public sealed record HealthDto(string Status);

public sealed record RegisterRequest(string Name, string? AccessCode);

public sealed record RestoreRequest(string Code);

public sealed record NameRequest(string Name);

/// <summary>The own profile. The recovery code comes formatted (K7QF-93MX-TR2D).</summary>
public sealed record MeDto(Guid Id, string Name, int AvatarVersion, string RecoveryCode);

public sealed record PersonDto(Guid Id, string Name, int AvatarVersion);

public sealed record BoardSummary(
    int Id, string Name, BoardFormat Format, DateTime ChangedUtc, bool IsCreator, int ThumbVersion,
    IReadOnlyList<PersonDto> Members, IReadOnlyList<Guid> Online);

/// <summary>Name and people of a board; also pushed to everybody in the board when it changes.</summary>
public sealed record BoardInfo(
    int Id, string Name, BoardFormat Format, Guid CreatorId,
    IReadOnlyList<PersonDto> Members, IReadOnlyList<Guid> Online);

public sealed record CreateBoardRequest(string Name, BoardFormat Format);

public sealed record JoinBoardRequest(string Code);

public sealed record UserRequest(Guid UserId);

public sealed record InviteDto(string Code);

/// <summary>An uploaded picture that can now be placed on the board it was uploaded for.</summary>
public sealed record ImageDto(Guid Id);

public sealed record ErrorDto(string Message);
