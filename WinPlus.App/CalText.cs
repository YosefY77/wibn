using System;
using System.Globalization;
using System.Linq;

namespace WinPlus
{
    /// <summary>Dates in words, in either calendar (Hijri Umm al-Qura or Gregorian), for the date converter.</summary>
    internal static class CalText
    {
        private static readonly UmAlQuraCalendar Um = new();
        private static readonly GregorianCalendar Greg = new();

        private static readonly string[] Months =
            { "يناير", "فبراير", "مارس", "أبريل", "مايو", "يونيو", "يوليو", "أغسطس", "سبتمبر", "أكتوبر", "نوفمبر", "ديسمبر" };
        private static readonly string[] MonthsEn =
            { "January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December" };
        internal static readonly string[] HijriMonths =
        {
            "محرم", "صفر", "ربيع الأول", "ربيع الآخر", "جمادى الأولى", "جمادى الآخرة",
            "رجب", "شعبان", "رمضان", "شوال", "ذو القعدة", "ذو الحجة",
        };
        internal static readonly string[] HijriMonthsEn =
        {
            "Muharram", "Safar", "Rabi al-Awwal", "Rabi al-Thani", "Jumada al-Ula", "Jumada al-Akhirah",
            "Rajab", "Shaban", "Ramadan", "Shawwal", "Dhu al-Qadah", "Dhu al-Hijjah",
        };
        private static readonly string[] Days = { "الأحد", "الاثنين", "الثلاثاء", "الأربعاء", "الخميس", "الجمعة", "السبت" };
        private static readonly string[] DaysEn = { "Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday" };

        /// <summary>Hijri (Umm al-Qura) or Gregorian; Gregorian outside the years Umm al-Qura knows (1900–2077).</summary>
        public static Calendar Of(bool hijri, DateTime day) => hijri && day >= Um.MinSupportedDateTime && day <= Um.MaxSupportedDateTime ? Um : Greg;

        public static string Month(int m, bool hijri) =>
            hijri ? (Lang.English ? HijriMonthsEn : HijriMonths)[m - 1] : (Lang.English ? MonthsEn : Months)[m - 1];

        public static string Weekday(DayOfWeek d) => (Lang.English ? DaysEn : Days)[(int)d];
        public static string Era(bool hijri) => hijri ? (Lang.English ? " AH" : "هـ") : "";

        /// <summary>A number, in Arabic-Indic digits if wanted.</summary>
        public static string Num(int n, bool indic) => Digits(n.ToString(CultureInfo.InvariantCulture), indic);

        public static string Digits(string s, bool indic) =>
            indic ? new string(s.Select(c => c is >= '0' and <= '9' ? (char)('٠' + (c - '0')) : c).ToArray()) : s;

        /// <summary>"13 نوفمبر 2026" or "22 جمادى الأولى 1448هـ" (the weekday first if wanted).</summary>
        public static string Date(DateTime d, bool hijri, bool indic, bool weekday = false)
        {
            var cal = Of(hijri, d);
            bool h = cal is UmAlQuraCalendar;
            string s = $"{Num(cal.GetDayOfMonth(d), indic)} {Month(cal.GetMonth(d), h)} {Num(cal.GetYear(d), indic)}{Era(h)}";
            return weekday ? $"{Weekday(d.DayOfWeek)}{(Lang.English ? ", " : "، ")}{s}" : s;
        }
    }
}
