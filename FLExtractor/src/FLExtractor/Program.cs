using FLExtractor;

Console.OutputEncoding = System.Text.Encoding.UTF8;

ExtractorOptions? options;
try
{
    options = ExtractorOptions.Parse(args);
}
catch (ArgumentException ex)
{
    Console.Error.WriteLine(ex.Message);
    Console.Error.WriteLine();
    Console.Error.WriteLine(ExtractorOptions.Usage);
    return 2;
}

if (options is null)
{
    Console.WriteLine(ExtractorOptions.Usage);
    return args.Length == 0 ? 2 : 0;
}

try
{
    var result = new ProjectExporter(options, Console.Out).Run();
    if (result is null) return 1;

    Console.WriteLine();
    Console.WriteLine($"Done. Open in FL Studio: {result.FlpPath}");
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"Error: {ex.Message}");
    return 1;
}
