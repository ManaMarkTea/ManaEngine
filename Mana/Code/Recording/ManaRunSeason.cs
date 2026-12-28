namespace Mana.Code.Recording
{
    /// <summary>
    /// Boards that start afresh every Monday, 00:00 UTC: the week is part of the board's name, so nothing has to be cleared
    /// for a new one to be empty. Weeks count from 1970.
    /// </summary>
    public static class ManaRunSeason
    {
        private const long Day = 24 * 3600;
        // 1 January 1970 was a Thursday, three days into its week.
        private const long DaysIntoWeek = 3;
        private const string Mark = "-w";

        public static int Week(long now) => (int)((now / Day + DaysIntoWeek) / 7);

        public static long Starts(int week) => (week * 7L - DaysIntoWeek) * Day;

        public static long Ends(int week) => Starts(week + 1);

        public static string Board(string course, int week) => $"{course}{Mark}{week}";

        /// <summary>The course and week a board name is made of; false for a board without a week.</summary>
        public static bool Read(string board, out string course, out int week)
        {
            course = "";
            week = 0;
            var at = board.LastIndexOf(Mark, StringComparison.Ordinal);
            if (at <= 0 || !int.TryParse(board.AsSpan(at + Mark.Length), System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out week) || Board(board[..at], week) != board)
            {
                return false;
            }
            course = board[..at];
            return true;
        }
    }
}
