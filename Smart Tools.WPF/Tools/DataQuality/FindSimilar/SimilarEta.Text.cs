namespace Smart_Tools.WPF.Controllers
{
    public sealed partial class SimilarEta
    {
        /// <summary>"45 s", "12 min", "3 h 05 min", "2 d 4 h": rounded so it doesn't flicker.</summary>
        public static string Format(TimeSpan left)
        {
            if (left.TotalSeconds < 58) return Loc.F("Str_FindSimilar_EtaSeconds", "{0} s", Math.Max(1, (int)Math.Round(left.TotalSeconds / 5) * 5));
            if (left.TotalMinutes < 60) return Loc.F("Str_FindSimilar_EtaMinutes", "{0} min", Math.Max(1, (int)Math.Round(left.TotalMinutes)));
            if (left.TotalHours < 48)
            {
                int totalMinutes = (int)Math.Round(left.TotalMinutes / 5) * 5;   // to the nearest 5 minutes
                return Loc.F("Str_FindSimilar_EtaHours", "{0} h {1:00} min", totalMinutes / 60, totalMinutes % 60);
            }
            int days = (int)left.TotalDays;
            return Loc.F("Str_FindSimilar_EtaDays", "{0} d {1} h", days, (int)Math.Round(left.TotalHours - days * 24));
        }
    }
}
