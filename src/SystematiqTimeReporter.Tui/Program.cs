using SystematiqTimeReporter.Cli;
using SystematiqTimeReporter.Tui;

var options = CliOptions.Parse(args);

if (options.ShowHelp)
{
    Console.WriteLine(HelpText.Build());
    return 0;
}

if (options.ShowVersion)
{
    Console.WriteLine($"Systematiq Time Reporter v{HelpText.Version}");
    return 0;
}

// Inga rapporteringsflaggor (eller uttryckligt --tui) => interaktivt läge.
if (options.IsBare || options.ForceTui)
{
    TuiApp.Run(options.ConfigPath, options.File);
    return 0;
}

// Annars: kommandoradsläge (headless).
return await CliApp.RunAsync(options);
