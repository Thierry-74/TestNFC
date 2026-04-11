/// <summary>
/// 32-card deck lookup (Belote) — maps NFC tag value (0-31) to card name.
/// Layout: 4 suits × 8 cards, suit = value / 8, rank = value % 8
/// </summary>
public static class CardDeck
{
    public struct Card
    {
        public string Rank;    // As, 7, 8, 9, 10, Valet, Dame, Roi
        public string Suit;    // Trèfle, Carreaux, Cœur, Pique
        public string Symbol;  // ♣ ♦ ♥ ♠
        public string Color;   // richtext hex color

        public string ShortName => $"{Rank} {Symbol}";
        public string FullName  => $"{Rank} de {Suit}";
    }

    private static readonly string[] Ranks = { "As", "7", "8", "9", "10", "Valet", "Dame", "Roi" };

    private static readonly (string name, string symbol, string color)[] Suits =
    {
        ("Trèfle",   "♣", "#2ECC40"),  // vert
        ("Carreaux", "♦", "#FF4136"),  // rouge
        ("Cœur",     "♥", "#FF4136"),  // rouge
        ("Pique",    "♠", "#DDDDDD"),  // blanc/gris
    };

    public static bool TryGet(int index, out Card card)
    {
        card = default;
        if (index < 0 || index > 31) return false;

        int suitIndex = index / 8;
        int rankIndex = index % 8;

        card = new Card
        {
            Rank   = Ranks[rankIndex],
            Suit   = Suits[suitIndex].name,
            Symbol = Suits[suitIndex].symbol,
            Color  = Suits[suitIndex].color,
        };
        return true;
    }
}
