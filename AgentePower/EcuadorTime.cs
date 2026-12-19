using System.Globalization;

namespace AgentePower;

/// <summary>
/// Utilidades centralizadas de fecha/hora oficial de Ecuador continental (America/Guayaquil, UTC-05:00 sin horario de verano).
/// La base de datos SQLite permanece estrictamente en UTC; estas funciones se usan solo para presentación, cálculos operativos y PDFs.
/// </summary>
public static class EcuadorTime
{
    public const string IanaTimeZoneId = "America/Guayaquil";

    private static readonly Lazy<TimeZoneInfo> EcuadorTimeZoneLazy = new(() =>
    {
        foreach (var id in new[] { IanaTimeZoneId, "SA Pacific Standard Time" })
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(id);
            }
            catch (TimeZoneNotFoundException) { }
            catch (InvalidTimeZoneException) { }
        }

        return TimeZoneInfo.CreateCustomTimeZone("ECU", TimeSpan.FromHours(-5), "Ecuador Time", "ECT");
    });

    public static TimeZoneInfo TimeZone => EcuadorTimeZoneLazy.Value;

    public static DateTime NowEcuador => TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, TimeZone);

    public static DateTime ToEcuador(DateTime dateTime)
    {
        var utc = dateTime.Kind switch
        {
            DateTimeKind.Utc => dateTime,
            DateTimeKind.Local => dateTime.ToUniversalTime(),
            _ => DateTime.SpecifyKind(dateTime, DateTimeKind.Utc)
        };
        return TimeZoneInfo.ConvertTimeFromUtc(utc, TimeZone);
    }

    public static string FormatDate(DateTime utcOrUnspecified) =>
        ToEcuador(utcOrUnspecified).ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

    public static string FormatDateTime(DateTime utcOrUnspecified) =>
        ToEcuador(utcOrUnspecified).ToString("dd/MM HH:mm", CultureInfo.InvariantCulture);

    public static string FormatYearMonth(DateTime utc) =>
        ToEcuador(utc).ToString("yyyyMM", CultureInfo.InvariantCulture);
}
