using System.IO;
using OpsDock.Infrastructure;

namespace OpsDock.App.Services;

internal static class ConsumerPlanChoice
{
    private static string FileName => Path.Combine(AppPaths.DataDirectory, "desktop-commander-plan.txt");
    internal static int Read()
    {
        try
        {
            var file = new FileInfo(FileName);
            if (!file.Exists || file.Length is < 3 or > 8) return 0;
            return File.ReadAllText(file.FullName) switch { "Free" => 1, "Pro" => 2, _ => 0 };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; }
    }

    internal static void Save(int choice)
    {
        if (choice is < 0 or > 2) return;
        try
        {
            // Holds only the user-selected tier, not account identity or credentials.
            Directory.CreateDirectory(AppPaths.DataDirectory);
            if (choice == 0) File.Delete(FileName);
            else File.WriteAllText(FileName, choice == 1 ? "Free" : "Pro");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    internal static string Describe(int choice) => choice switch
    {
        1 => ConsumerAppearance.Tr("Free: 10 000 вызовов в месяц. Сброс 1-го числа в 00:00 UTC. Точный остаток смотри в кабинете.",
            "Free: 10,000 calls per month. Resets on the 1st at 00:00 UTC. Check your exact balance in the dashboard."),
        2 => ConsumerAppearance.Tr("Pro: без месячного лимита вызовов Desktop Commander.", "Pro: no monthly Desktop Commander call limit."),
        _ => ConsumerAppearance.Tr("Какой у тебя тариф Desktop Commander? Это не тариф ChatGPT.", "Which Desktop Commander plan do you have? This is separate from ChatGPT.")
    };
}
