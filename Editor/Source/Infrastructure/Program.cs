using System.Windows;
namespace Gp200.Replica;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        AppDomain.CurrentDomain.UnhandledException += (s, e) =>
        {
            try { File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "crash.log"), e.ExceptionObject?.ToString()); } catch {}
        };
        // Single-instance guard: two editors opening the GP-200 MIDI ports per query starve
        // each other (replies go to whichever app holds the input at that moment).
        Mutex? singleInstance=null;
        if(!args.Contains("--self-test"))
        {
            bool createdNew;
            try{singleInstance=new Mutex(true,@"Local\GP200ReplicaSingleInstance",out createdNew);}
            catch(AbandonedMutexException){createdNew=true;singleInstance=null;}
            if(!createdNew)
            {
                string lang="en";try{lang=AppPreferences.Load().Language;}catch{}
                MessageBox.Show(lang=="es"?"GP200 Replica ya está en ejecución. Cierra la otra instancia (y el editor oficial) antes de conectar con el GP-200.":"GP200 Replica is already running. Close the other instance (and the official editor) before connecting to the GP-200.","GP200 Replica",MessageBoxButton.OK,MessageBoxImage.Warning);
                singleInstance?.Dispose();
                return 0;
            }
        }
        try
        {
            if(args.Contains("--self-test"))
            {
                return QaHarness.RunAllAsync().GetAwaiter().GetResult();
            }

            var unknown=args.FirstOrDefault(a=>a.StartsWith("--",StringComparison.Ordinal)&&a is not ("--english" or "--spanish" or "--self-test"));
            if(unknown!=null){Console.Error.WriteLine("Unsupported command-line option.");return 2;}
            UiText.Language = args.Contains("--spanish") ? "es" : args.Contains("--english") ? "en" : AppPreferences.Load().Language;
            var app = new Application();
            DarkUiTheme.ApplyGlobalAuraCodeTheme();
            app.DispatcherUnhandledException += (s, e) =>
            {
                try { File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "crash.log"), e.Exception?.ToString()); } catch {}
            };
            app.Run(new EditorWindow(args.Where(p => p.EndsWith(".prst", StringComparison.OrdinalIgnoreCase)).ToArray(), !AppPreferences.ProfileSelectionRequired));
            return 0;
        }
        catch (Exception e)
        {
            try { File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "crash.log"), e.ToString()); } catch {}
            UiDialogs.Show(e.Message, "GP200 Replica");
            return 1;
        }
        finally
        {
            if(singleInstance!=null){try{singleInstance.ReleaseMutex();}catch{} singleInstance.Dispose();}
        }
    }
}
