using System.Security.Cryptography;

namespace UnoChess.Core;

/// <summary>Authoritative room state. Share only ViewFor(player), never the complete game.</summary>
public sealed class UnoGame
{
    private ChessPosition _position = ChessPosition.FromFen(ChessPosition.InitialFen);
    private List<UnoCard>[] _hands = [[], []];
    private List<UnoCard> _drawPile = [];
    private readonly List<UnoCard> _discard = [];
    private PieceColor[] _playerColors = [PieceColor.White, PieceColor.Black];
    private readonly List<string> _log = [];
    private readonly Random? _random;
    private int _currentPlayer;
    private int _movesRemaining;
    private int _pendingDrawCount;
    private bool _skipOpponent;
    private string _phase = "card";
    private CardColor _activeColor;
    private int? _winner;
    private string? _result;
    private int _revision;
    private ChessMove? _lastMove;

    public UnoGame(int? seed = null)
    {
        _random = seed is int value ? new Random(value) : null;
        _drawPile = CreateDeck();
        Shuffle(_drawPile);
        for (var card = 0; card < 5; card++)
            for (var player = 0; player < 2; player++)
                _hands[player].Add(TakeCard()!);
        var initialIndex = _drawPile.FindIndex(c => c.Kind == CardKind.Number);
        _discard.Add(_drawPile[initialIndex]);
        _drawPile.RemoveAt(initialIndex);
        _activeColor = TopCard.Color;
        AddLog("Game started. Player 1 controls White and plays first.");
    }

    private UnoCard TopCard => _discard[^1];

    public GameView ViewFor(int player)
    {
        if (player is < 0 or > 1) throw new ArgumentOutOfRangeException(nameof(player));
        return new GameView
        {
            Board = _position.Board.Select(p => p?.Copy()).ToArray(),
            Hand = _hands[player].Select(c => c.Copy()).ToList(),
            HandCounts = [_hands[0].Count, _hands[1].Count],
            TopCard = TopCard.Copy(),
            ActiveColor = _activeColor,
            CurrentPlayer = _currentPlayer,
            PlayerColors = (PieceColor[])_playerColors.Clone(),
            MovesRemaining = _movesRemaining,
            PendingDrawCount = _pendingDrawCount,
            Phase = _phase,
            Winner = _winner,
            Result = _result,
            InCheck = _position.InCheck(_playerColors[_currentPlayer]),
            Revision = _revision,
            Log = [.. _log],
            LegalMoves = _phase == "move" && player == _currentPlayer ? _position.LegalMoves(_playerColors[player]) : [],
            LastMove = _lastMove?.Copy()
        };
    }

    public ActionResult Apply(int player, GameAction action)
    {
        if (player is < 0 or > 1) return Fail("Unknown player.");
        if (action is null) return Fail("An action is required.");
        if (_phase == "finished") return Fail("This game has finished.");
        if (player != _currentPlayer) return Fail("Wait for your turn.");
        var result = action.Kind switch
        {
            "play" => PlayCard(action),
            "draw" => DrawCard(),
            "move" => MovePiece(action),
            _ => Fail("Unknown action.")
        };
        if (result.Success) _revision++;
        return result;
    }

    private ActionResult PlayCard(GameAction action)
    {
        if (_phase != "card") return Fail("Finish your chess moves before playing another card.");
        var card = _hands[_currentPlayer].FirstOrDefault(c => c.Id == action.CardId);
        if (card is null) return Fail("That card is not in your hand.");
        if (!IsPlayable(card)) return Fail(_pendingDrawCount > 0
            ? "Stack a matching Draw 2 or Wild Draw 4, or draw to accept the pending penalty."
            : "Match the active color, number or action symbol, or play a wild card.");
        var wild = card.Kind is CardKind.Wild or CardKind.WildDrawFour;
        if (wild && action.ChosenColor is not (CardColor.Red or CardColor.Yellow or CardColor.Green or CardColor.Blue))
            return Fail("Choose red, yellow, green or blue for your wild card.");

        _hands[_currentPlayer].Remove(card);
        _discard.Add(card);
        _activeColor = wild ? action.ChosenColor : card.Color;
        AddLog($"Player {_currentPlayer + 1} plays {Describe(card)}{(wild ? $" and chooses {_activeColor.ToString().ToLowerInvariant()}" : "")}.");
        if (_hands[_currentPlayer].Count == 0)
        {
            Finish(_currentPlayer, $"Player {_currentPlayer + 1} wins by playing their last Uno card!");
            return Ok();
        }

        _movesRemaining = card.Kind == CardKind.Number ? card.Number : 1;
        _skipOpponent = card.Kind == CardKind.Skip;
        if (card.Kind == CardKind.Reverse)
        {
            (_playerColors[0], _playerColors[1]) = (_playerColors[1], _playerColors[0]);
            AddLog("Reverse! Players swap White and Black; the board rotates.");
            // The king that was checked now belongs to the other player, who must get a response.
            if (_position.InCheck(_playerColors[1 - _currentPlayer]))
            {
                EndTurn();
                return Ok();
            }
        }
        if (card.Kind is CardKind.DrawTwo or CardKind.WildDrawFour)
        {
            _pendingDrawCount += card.Kind == CardKind.DrawTwo ? 2 : 4;
            AddLog($"Draw penalty is now {_pendingDrawCount}. The next player may stack a matching draw card or accept the penalty.");
        }
        if (_movesRemaining == 0) EndTurn();
        else
        {
            _phase = "move";
            EvaluateCurrentPlayer();
        }
        return Ok();
    }

    private ActionResult DrawCard()
    {
        if (_phase != "card") return Fail("Finish your chess moves before drawing a card.");
        if (_pendingDrawCount > 0)
        {
            var requested = _pendingDrawCount;
            var penaltyDrawn = 0;
            while (penaltyDrawn < requested && TakeCard() is { } penaltyCard)
            {
                _hands[_currentPlayer].Add(penaltyCard);
                penaltyDrawn++;
            }
            _pendingDrawCount = 0;
            AddLog($"Player {_currentPlayer + 1} accepts the {requested}-card penalty and draws {penaltyDrawn} card{(penaltyDrawn == 1 ? "" : "s")}{(penaltyDrawn < requested ? " (the available deck is exhausted)" : "")}. Their card turn continues.");
            return Ok();
        }
        if (_hands[_currentPlayer].Any(IsPlayable)) return Fail("You have a playable card. Play it before moving.");
        var drawn = 0;
        while (TakeCard() is { } card)
        {
            _hands[_currentPlayer].Add(card);
            drawn++;
            if (IsPlayable(card))
            {
                AddLog($"Player {_currentPlayer + 1} draws {drawn} card{(drawn == 1 ? "" : "s")} and finds a playable card.");
                return Ok();
            }
        }
        // TakeCard recycles every old discard at most once during this action.
        // A finite deck can run out without a match, so release the turn safely.
        AddLog($"Player {_currentPlayer + 1} draws {drawn} card{(drawn == 1 ? "" : "s")}. No cards remain to draw, so they pass.");
        EndTurn();
        return Ok();
    }

    private ActionResult MovePiece(GameAction action)
    {
        if (_phase != "move") return Fail("Play an Uno card before moving a chess piece.");
        if (action.From is < 0 or >= 64 || action.To is < 0 or >= 64)
            return Fail("Choose squares on the chess board.");
        if (action.Promotion is not (PieceKind.Queen or PieceKind.Rook or PieceKind.Bishop or PieceKind.Knight))
            return Fail("A pawn can promote to a queen, rook, bishop or knight.");
        var move = _position.LegalMoves(_playerColors[_currentPlayer]).FirstOrDefault(m =>
            m.From == action.From && m.To == action.To && m.Promotion == action.Promotion);
        if (move is null) return Fail("That move is not legal. Your king must remain safe.");
        var color = _playerColors[_currentPlayer];
        var wasPromotion = _position.Board[move.From]!.Kind == PieceKind.Pawn && move.To / 8 is 0 or 7;
        _position.Apply(move);
        _lastMove = move.Copy();
        _movesRemaining--;
        AddLog($"{color}: {Square(move.From)} → {Square(move.To)}{(wasPromotion ? $" = {move.Promotion}" : "")}.");
        if (_position.InCheck(_playerColors[1 - _currentPlayer]))
        {
            AddLog("Check! The other player gets a response; remaining moves and skip are waived.");
            EndTurn();
        }
        else if (_movesRemaining == 0) EndTurn();
        else if (_position.LegalMoves(color).Count == 0)
        {
            // In a multi-move turn a side can exhaust its mobility before its budget.
            // The opponent gets the next turn rather than leaving the game stuck.
            EndTurn();
        }
        return Ok();
    }

    private bool IsPlayable(UnoCard card) =>
        (_pendingDrawCount == 0 || card.Kind is CardKind.DrawTwo or CardKind.WildDrawFour) &&
        (card.Kind is CardKind.Wild or CardKind.WildDrawFour || card.Color == _activeColor ||
        (card.Kind == CardKind.Number && TopCard.Kind == CardKind.Number && card.Number == TopCard.Number) ||
        (card.Kind != CardKind.Number && card.Kind == TopCard.Kind));

    private void EndTurn()
    {
        var opponent = 1 - _currentPlayer;
        if (_skipOpponent && !_position.InCheck(_playerColors[opponent]))
            AddLog($"Player {opponent + 1} is skipped. Player {_currentPlayer + 1} plays again.");
        else _currentPlayer = opponent;
        _skipOpponent = false;
        _movesRemaining = 0;
        _phase = "card";
        EvaluateCurrentPlayer();
    }

    private void EvaluateCurrentPlayer()
    {
        var color = _playerColors[_currentPlayer];
        if (_position.LegalMoves(color).Count != 0) return;
        if (_position.InCheck(color))
            Finish(1 - _currentPlayer, $"Player {2 - _currentPlayer} wins by checkmate!");
        else Finish(null, "Draw by stalemate.");
    }

    private void Finish(int? winner, string result)
    {
        _phase = "finished";
        _winner = winner;
        _result = result;
        _movesRemaining = 0;
        _pendingDrawCount = 0;
        _skipOpponent = false;
        AddLog(result);
    }

    private UnoCard? TakeCard()
    {
        if (_drawPile.Count == 0 && _discard.Count > 1)
        {
            _drawPile.AddRange(_discard.Take(_discard.Count - 1));
            _discard.RemoveRange(0, _discard.Count - 1);
            Shuffle(_drawPile);
        }
        if (_drawPile.Count == 0) return null;
        var card = _drawPile[0];
        _drawPile.RemoveAt(0);
        return card;
    }

    private void Shuffle(List<UnoCard> cards)
    {
        for (var i = cards.Count - 1; i > 0; i--)
        {
            var swap = _random?.Next(i + 1) ?? RandomNumberGenerator.GetInt32(i + 1);
            (cards[i], cards[swap]) = (cards[swap], cards[i]);
        }
    }

    private void AddLog(string message)
    {
        _log.Add(message);
        if (_log.Count > 60) _log.RemoveAt(0);
    }

    private static string Square(int index) => $"{(char)('a' + index % 8)}{8 - index / 8}";
    private static ActionResult Ok() => new() { Success = true };
    private static ActionResult Fail(string error) => new() { Error = error };
    private static string Describe(UnoCard card) => card.Kind switch
    {
        CardKind.Number => $"{card.Color.ToString().ToLowerInvariant()} {card.Number}",
        CardKind.Reverse => $"{card.Color.ToString().ToLowerInvariant()} Reverse",
        CardKind.Skip => $"{card.Color.ToString().ToLowerInvariant()} Skip",
        CardKind.DrawTwo => $"{card.Color.ToString().ToLowerInvariant()} Draw 2",
        CardKind.Wild => "Wild",
        _ => "Wild Draw 4"
    };

    internal static List<UnoCard> CreateDeck()
    {
        var deck = new List<UnoCard>(108);
        foreach (var color in new[] { CardColor.Red, CardColor.Yellow, CardColor.Green, CardColor.Blue })
        {
            Add(color, CardKind.Number, 0);
            for (var number = 1; number <= 9; number++)
            {
                Add(color, CardKind.Number, number);
                Add(color, CardKind.Number, number);
            }
            foreach (var kind in new[] { CardKind.Reverse, CardKind.Skip, CardKind.DrawTwo })
            {
                Add(color, kind);
                Add(color, kind);
            }
        }
        for (var copy = 0; copy < 4; copy++)
        {
            Add(CardColor.Wild, CardKind.Wild);
            Add(CardColor.Wild, CardKind.WildDrawFour);
        }
        return deck;

        void Add(CardColor color, CardKind kind, int number = 0) =>
            deck.Add(new UnoCard { Id = deck.Count, Color = color, Kind = kind, Number = number });
    }

    internal static UnoGame CreateForTesting(GameFixture fixture)
    {
        var game = new UnoGame(0)
        {
            _position = ChessPosition.FromFen(fixture.Fen),
            _hands = fixture.Hands.Select(h => h.Select(c => c.Copy()).ToList()).ToArray(),
            _drawPile = fixture.DrawPile.Select(c => c.Copy()).ToList(),
            _playerColors = (PieceColor[])fixture.PlayerColors.Clone(),
            _currentPlayer = fixture.CurrentPlayer,
            _movesRemaining = fixture.MovesRemaining,
            _pendingDrawCount = fixture.PendingDrawCount,
            _phase = fixture.Phase,
            _activeColor = fixture.ActiveColor,
            _skipOpponent = fixture.SkipOpponent
        };
        game._discard.Clear();
        game._discard.Add(fixture.TopCard.Copy());
        game._log.Clear();
        return game;
    }
}
