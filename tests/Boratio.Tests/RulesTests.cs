using Boratio.Core;

namespace Boratio.Tests;

public class CodesTests
{
    [Fact]
    public void Generated_codes_have_the_right_length_and_alphabet()
    {
        var recovery = Codes.NewRecovery();
        var invite = Codes.NewInvite();

        Assert.True(Codes.IsValid(recovery, Codes.RecoveryLength));
        Assert.True(Codes.IsValid(invite, Codes.InviteLength));
        Assert.DoesNotContain(Codes.Alphabet, c => "01ILO".Contains(c));
    }

    [Fact]
    public void Codes_are_not_repeated()
        => Assert.Equal(200, Enumerable.Range(0, 200).Select(_ => Codes.NewInvite()).Distinct().Count());

    [Fact]
    public void Format_groups_by_four()
    {
        Assert.Equal("K7QF-93MX-TR2D", Codes.Format("K7QF93MXTR2D"));
        Assert.Equal("ABCD-EFGH", Codes.Format("ABCDEFGH"));
    }

    [Theory]
    [InlineData("K7QF-93MX-TR2D", "K7QF93MXTR2D")]
    [InlineData(" k7qf 93mx tr2d ", "K7QF93MXTR2D")]
    [InlineData("k7qf93mxtr2d", "K7QF93MXTR2D")]
    [InlineData("K7QF–93MX_TR2D", "K7QF93MXTR2D")]
    public void Normalize_forgives_how_people_type(string typed, string expected)
        => Assert.Equal(expected, Codes.Normalize(typed));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("K7QF-93MX-TR2!")]
    [InlineData("K7QF-93MX-TR20")] // 0 is not in the alphabet
    [InlineData("<script>")]
    public void Normalize_rejects_anything_else(string? typed)
        => Assert.False(Codes.IsValid(Codes.Normalize(typed), Codes.RecoveryLength));

    [Fact]
    public void A_code_of_the_wrong_length_is_not_valid()
    {
        Assert.False(Codes.IsValid("K7QF93MX", Codes.RecoveryLength));
        Assert.False(Codes.IsValid("K7QF93MXTR2D", Codes.InviteLength));
    }
}

public class NamesTests
{
    [Theory]
    [InlineData("Alex", "Alex")]
    [InlineData("  Alex  ", "Alex")]
    [InlineData("Anna   Lena", "Anna Lena")]
    [InlineData("Mia\n\tMaus", "Mia Maus")]
    [InlineData("Zoë 🎨", "Zoë 🎨")]
    public void Clean_tidies_names(string input, string expected)
        => Assert.Equal(expected, Names.Clean(input, Names.MaxUser));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\u0000\u0001")]
    [InlineData("Ein viel zu langer Name für ein Profil")]
    public void Clean_rejects_empty_and_too_long_names(string? input)
        => Assert.Null(Names.Clean(input, Names.MaxUser));

    [Fact]
    public void Board_names_may_be_longer_than_user_names()
        => Assert.NotNull(Names.Clean("Ein viel zu langer Name für ein Profil", Names.MaxBoard));
}

public class BoardRightsTests
{
    private static string? Member(BoardOperation op, bool targetIsActor = false, bool targetIsMember = true)
        => BoardRights.Check(op, actorIsMember: true, actorIsCreator: false, targetIsActor, targetIsMember);

    private static string? Creator(BoardOperation op, bool targetIsActor = false, bool targetIsMember = true)
        => BoardRights.Check(op, actorIsMember: true, actorIsCreator: true, targetIsActor, targetIsMember);

    [Fact]
    public void Somebody_who_is_not_a_member_may_do_nothing()
    {
        foreach (var op in Enum.GetValues<BoardOperation>())
            Assert.NotNull(BoardRights.Check(op, actorIsMember: false, actorIsCreator: false));
    }

    [Fact]
    public void Every_member_may_use_the_board()
    {
        Assert.Null(Member(BoardOperation.Use));
        Assert.Null(Creator(BoardOperation.Use));
    }

    [Theory]
    [InlineData(BoardOperation.Rename)]
    [InlineData(BoardOperation.Delete)]
    [InlineData(BoardOperation.RenewInvite)]
    public void Managing_the_board_is_for_the_creator_only(BoardOperation op)
    {
        Assert.NotNull(Member(op));
        Assert.Null(Creator(op));
    }

    [Fact]
    public void A_member_may_leave_but_not_remove_others()
    {
        Assert.Null(Member(BoardOperation.RemoveMember, targetIsActor: true));
        Assert.NotNull(Member(BoardOperation.RemoveMember));
    }

    [Fact]
    public void The_creator_may_remove_members_but_cannot_leave()
    {
        Assert.Null(Creator(BoardOperation.RemoveMember));
        Assert.NotNull(Creator(BoardOperation.RemoveMember, targetIsActor: true));
        Assert.NotNull(Creator(BoardOperation.RemoveMember, targetIsMember: false));
    }

    [Fact]
    public void Only_the_creator_hands_the_board_over_and_only_to_another_member()
    {
        Assert.Null(Creator(BoardOperation.HandOver));
        Assert.NotNull(Creator(BoardOperation.HandOver, targetIsActor: true));
        Assert.NotNull(Creator(BoardOperation.HandOver, targetIsMember: false));
        Assert.NotNull(Member(BoardOperation.HandOver));
    }
}
