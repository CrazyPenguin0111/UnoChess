namespace UnoChess.Core;

/// <summary>Chess legality independent of turn scheduling, which belongs to UnoGame.</summary>
internal sealed class ChessPosition
{
    internal const string InitialFen = "rnbqkbnr/pppppppp/8/8/8/8/PPPPPPPP/RNBQKBNR w KQkq - 0 1";
    private static readonly (int R, int C)[] KnightSteps = [(-2,-1),(-2,1),(-1,-2),(-1,2),(1,-2),(1,2),(2,-1),(2,1)];
    private static readonly (int R, int C)[] Diagonals = [(-1,-1),(-1,1),(1,-1),(1,1)];
    private static readonly (int R, int C)[] Straights = [(-1,0),(1,0),(0,-1),(0,1)];
    private static readonly PieceKind[] Promotions = [PieceKind.Queen, PieceKind.Rook, PieceKind.Bishop, PieceKind.Knight];
    internal Piece?[] Board { get; private set; } = new Piece?[64];
    private string _castling = "KQkq";
    private int _enPassant = -1;

    internal static PieceColor Opposite(PieceColor color) => color == PieceColor.White ? PieceColor.Black : PieceColor.White;

    internal static ChessPosition FromFen(string fen)
    {
        var parts = fen.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 4) throw new ArgumentException("A full board, active color, castling rights and en passant square are required.", nameof(fen));
        var ranks = parts[0].Split('/');
        if (ranks.Length != 8) throw new ArgumentException("A chess board has eight ranks.", nameof(fen));
        var position = new ChessPosition { _castling = parts[2] == "-" ? "" : parts[2] };
        for (var row = 0; row < 8; row++)
        {
            var col = 0;
            foreach (var symbol in ranks[row])
            {
                if (symbol is >= '1' and <= '8') { col += symbol - '0'; continue; }
                if (col >= 8) throw new ArgumentException("Invalid FEN rank.", nameof(fen));
                var kind = char.ToLowerInvariant(symbol) switch
                {
                    'p' => PieceKind.Pawn, 'n' => PieceKind.Knight, 'b' => PieceKind.Bishop,
                    'r' => PieceKind.Rook, 'q' => PieceKind.Queen, 'k' => PieceKind.King,
                    _ => throw new ArgumentException("Invalid FEN piece.", nameof(fen))
                };
                position.Board[row * 8 + col++] = new Piece { Color = char.IsUpper(symbol) ? PieceColor.White : PieceColor.Black, Kind = kind };
            }
            if (col != 8) throw new ArgumentException("Invalid FEN rank.", nameof(fen));
        }
        if (parts[3] != "-")
        {
            if (parts[3].Length != 2 || parts[3][0] is < 'a' or > 'h' || parts[3][1] is < '1' or > '8')
                throw new ArgumentException("Invalid en passant square.", nameof(fen));
            position._enPassant = ('8' - parts[3][1]) * 8 + parts[3][0] - 'a';
        }
        foreach (var color in Enum.GetValues<PieceColor>())
            if (position.Board.Count(p => p is { Kind: PieceKind.King } && p.Color == color) != 1)
                throw new ArgumentException("Each side must have exactly one king.", nameof(fen));
        return position;
    }

    internal ChessPosition Copy() => new()
    {
        Board = Board.Select(p => p?.Copy()).ToArray(), _castling = _castling, _enPassant = _enPassant
    };

    internal List<ChessMove> LegalMoves(PieceColor color)
    {
        var legal = new List<ChessMove>();
        for (var from = 0; from < 64; from++)
        {
            if (Board[from] is not { } piece || piece.Color != color) continue;
            foreach (var move in PseudoMoves(from, piece))
            {
                var next = Copy();
                next.Apply(move);
                if (!next.InCheck(color)) legal.Add(move);
            }
        }
        return legal;
    }

    internal bool InCheck(PieceColor color)
    {
        var king = Array.FindIndex(Board, p => p is { Kind: PieceKind.King } && p.Color == color);
        return king < 0 || IsAttacked(king, Opposite(color));
    }

    private bool IsAttacked(int square, PieceColor by)
    {
        var row = square / 8;
        var col = square % 8;
        var pawnRow = row + (by == PieceColor.White ? 1 : -1);
        foreach (var dc in new[] { -1, 1 })
            if (Inside(pawnRow, col + dc) && Board[pawnRow * 8 + col + dc] is { Kind: PieceKind.Pawn } pawn && pawn.Color == by)
                return true;
        foreach (var step in KnightSteps)
            if (Inside(row + step.R, col + step.C) && Board[(row + step.R) * 8 + col + step.C] is { Kind: PieceKind.Knight } knight && knight.Color == by)
                return true;
        foreach (var step in Diagonals.Concat(Straights))
        {
            var r = row + step.R;
            var c = col + step.C;
            var distance = 1;
            while (Inside(r, c))
            {
                if (Board[r * 8 + c] is { } p)
                {
                    if (p.Color == by && (p.Kind == PieceKind.Queen ||
                        (distance == 1 && p.Kind == PieceKind.King) ||
                        (step.R != 0 && step.C != 0 && p.Kind == PieceKind.Bishop) ||
                        ((step.R == 0 || step.C == 0) && p.Kind == PieceKind.Rook))) return true;
                    break;
                }
                r += step.R;
                c += step.C;
                distance++;
            }
        }
        return false;
    }

    private IEnumerable<ChessMove> PseudoMoves(int from, Piece piece)
    {
        var row = from / 8;
        var col = from % 8;
        if (piece.Kind == PieceKind.Pawn)
        {
            var step = piece.Color == PieceColor.White ? -1 : 1;
            var nextRow = row + step;
            if (!Inside(nextRow, col)) yield break;
            if (Board[nextRow * 8 + col] is null)
            {
                foreach (var move in PawnMoves(from, nextRow * 8 + col)) yield return move;
                if (row == (piece.Color == PieceColor.White ? 6 : 1) && Board[(row + step * 2) * 8 + col] is null)
                    yield return new ChessMove { From = from, To = (row + step * 2) * 8 + col };
            }
            foreach (var dc in new[] { -1, 1 })
            {
                if (!Inside(nextRow, col + dc)) continue;
                var to = nextRow * 8 + col + dc;
                var victim = Board[to];
                var enPassantPawn = Board[row * 8 + col + dc];
                if ((victim is not null && victim.Color != piece.Color && victim.Kind != PieceKind.King) ||
                    (to == _enPassant && victim is null && enPassantPawn is { Kind: PieceKind.Pawn } && enPassantPawn.Color != piece.Color))
                    foreach (var move in PawnMoves(from, to)) yield return move;
            }
            yield break;
        }
        if (piece.Kind is PieceKind.Knight or PieceKind.King)
        {
            var steps = piece.Kind == PieceKind.Knight ? KnightSteps : Diagonals.Concat(Straights);
            foreach (var step in steps)
            {
                var r = row + step.R;
                var c = col + step.C;
                if (Inside(r, c) && CanOccupy(r * 8 + c, piece.Color))
                    yield return new ChessMove { From = from, To = r * 8 + c };
            }
            if (piece.Kind == PieceKind.King)
                foreach (var move in CastleMoves(from, piece.Color)) yield return move;
            yield break;
        }
        var directions = piece.Kind switch
        {
            PieceKind.Bishop => Diagonals.AsEnumerable(),
            PieceKind.Rook => Straights.AsEnumerable(),
            _ => Diagonals.Concat(Straights)
        };
        foreach (var step in directions)
        {
            var r = row + step.R;
            var c = col + step.C;
            while (Inside(r, c))
            {
                var to = r * 8 + c;
                if (CanOccupy(to, piece.Color)) yield return new ChessMove { From = from, To = to };
                if (Board[to] is not null) break;
                r += step.R;
                c += step.C;
            }
        }
    }

    private static IEnumerable<ChessMove> PawnMoves(int from, int to)
    {
        if (to / 8 is 0 or 7)
        {
            foreach (var kind in Promotions) yield return new ChessMove { From = from, To = to, Promotion = kind };
        }
        else yield return new ChessMove { From = from, To = to };
    }

    private IEnumerable<ChessMove> CastleMoves(int from, PieceColor color)
    {
        var home = color == PieceColor.White ? 60 : 4;
        if (from != home || InCheck(color)) yield break;
        var enemy = Opposite(color);
        if (_castling.Contains(color == PieceColor.White ? 'K' : 'k') &&
            Board[home + 3] is { Kind: PieceKind.Rook } kingRook && kingRook.Color == color &&
            Board[home + 1] is null && Board[home + 2] is null &&
            !IsAttacked(home + 1, enemy) && !IsAttacked(home + 2, enemy))
            yield return new ChessMove { From = home, To = home + 2 };
        if (_castling.Contains(color == PieceColor.White ? 'Q' : 'q') &&
            Board[home - 4] is { Kind: PieceKind.Rook } queenRook && queenRook.Color == color &&
            Board[home - 1] is null && Board[home - 2] is null && Board[home - 3] is null &&
            !IsAttacked(home - 1, enemy) && !IsAttacked(home - 2, enemy))
            yield return new ChessMove { From = home, To = home - 2 };
    }

    private bool CanOccupy(int square, PieceColor color) => Board[square] is null || (Board[square]!.Color != color && Board[square]!.Kind != PieceKind.King);
    private static bool Inside(int row, int col) => row is >= 0 and < 8 && col is >= 0 and < 8;

    internal void Apply(ChessMove move)
    {
        var piece = Board[move.From] ?? throw new InvalidOperationException("The source square is empty.");
        var captured = Board[move.To];
        if (piece.Kind == PieceKind.Pawn && move.To == _enPassant && captured is null && move.From % 8 != move.To % 8)
            Board[move.To + (piece.Color == PieceColor.White ? 8 : -8)] = null;
        _enPassant = piece.Kind == PieceKind.Pawn && Math.Abs(move.To - move.From) == 16 ? (move.From + move.To) / 2 : -1;
        if (piece.Kind == PieceKind.King)
        {
            RemoveRights(piece.Color == PieceColor.White ? "KQ" : "kq");
            if (Math.Abs(move.To - move.From) == 2)
            {
                var rookFrom = move.To > move.From ? move.From + 3 : move.From - 4;
                var rookTo = move.To > move.From ? move.From + 1 : move.From - 1;
                Board[rookTo] = Board[rookFrom];
                Board[rookFrom] = null;
            }
        }
        if (piece.Kind == PieceKind.Rook) RemoveRookRight(move.From);
        if (captured is { Kind: PieceKind.Rook }) RemoveRookRight(move.To);
        Board[move.From] = null;
        Board[move.To] = piece.Kind == PieceKind.Pawn && move.To / 8 is 0 or 7
            ? new Piece { Color = piece.Color, Kind = move.Promotion }
            : piece;
    }

    private void RemoveRookRight(int square) => RemoveRights(square switch { 0 => "q", 7 => "k", 56 => "Q", 63 => "K", _ => "" });
    private void RemoveRights(string rights)
    {
        foreach (var right in rights) _castling = _castling.Replace(right.ToString(), "", StringComparison.Ordinal);
    }
}
