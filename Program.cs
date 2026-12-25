namespace ElToqueDolar;

internal static class Program
{
    private const string SingleInstanceMutexName = @"Local\ElToqueDolarTray";

    [STAThread]
    private static void Main()
    {
        // Una sola instancia: si ya está abierta, la segunda simplemente se cierra.
        using var mutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out var isFirstInstance);
        if (!isFirstInstance)
        {
            return;
        }

        ApplicationConfiguration.Initialize();
        using var context = new TrayAppContext();
        Application.Run(context);
    }
}
