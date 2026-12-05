using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("UnoChess.Tests")]

namespace UnoChess.Core;

public enum PieceColor { White, Black }
public enum PieceKind { Pawn, Knight, Bishop, Rook, Queen, King }
public enum CardColor { Red, Yellow, Green, Blue, Wild }
public enum CardKind { Number, Reverse, Skip, DrawTwo, Wild, WildDrawFour }

public sealed class Piece
{
    public PieceColor Color { get; set; }
    public PieceKind Kind { get; set; }
    internal Piece Copy() => new() { Color = Color, Kind = Kind };
}

public sealed class UnoCard
{
    public int Id { get; set; }
    public CardColor Color { get; set; }
    public CardKind Kind { get; set; }
    public int Number { get; set; }
    internal UnoCard Copy() => new() { Id = Id, Color = Color, Kind = Kind, Number = Number };
}

public sealed class ChessMove
{
    public int From { get; set; }
    public int To { get; set; }
    public PieceKind Promotion { get; set; } = PieceKind.Queen;
    internal ChessMove Copy() => new() { From = From, To = To, Promotion = Promotion };
}

public sealed class GameAction
{
    public string Kind { get; set; } = "";
    public int CardId { get; set; } = -1;
    public int From { get; set; }
    public int To { get; set; }
    public PieceKind Promotion { get; set; } = PieceKind.Queen;
    public CardColor ChosenColor { get; set; } = CardColor.Red;
}

public sealed class ActionResult
{
    public bool Success { get; set; }
    public string? Error { get; set; }
}

public sealed class GameView
{
    public Piece?[] Board { get; set; } = new Piece?[64];
    public List<UnoCard> Hand { get; set; } = [];
    public int[] HandCounts { get; set; } = [0, 0];
    public UnoCard TopCard { get; set; } = new();
    public CardColor ActiveColor { get; set; }
    public int CurrentPlayer { get; set; }
    public PieceColor[] PlayerColors { get; set; } = [PieceColor.White, PieceColor.Black];
    public int MovesRemaining { get; set; }
    public int PendingDrawCount { get; set; }
    public string Phase { get; set; } = "card";
    public int? Winner { get; set; }
    public string? Result { get; set; }
    public bool InCheck { get; set; }
    public int Revision { get; set; }
    public List<string> Log { get; set; } = [];
    public List<ChessMove> LegalMoves { get; set; } = [];
    public ChessMove? LastMove { get; set; }
}

internal sealed class GameFixture
{
    public string Fen { get; init; } = ChessPosition.InitialFen;
    public List<UnoCard>[] Hands { get; init; } = [[], []];
    public List<UnoCard> DrawPile { get; init; } = [];
    public UnoCard TopCard { get; init; } = new() { Id = 1000, Color = CardColor.Red, Kind = CardKind.Number, Number = 5 };
    public CardColor ActiveColor { get; init; } = CardColor.Red;
    public int CurrentPlayer { get; init; }
    public PieceColor[] PlayerColors { get; init; } = [PieceColor.White, PieceColor.Black];
    public int MovesRemaining { get; init; }
    public int PendingDrawCount { get; init; }
    public string Phase { get; init; } = "card";
    public bool SkipOpponent { get; init; }
}
