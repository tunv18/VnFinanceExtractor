namespace VnFinanceExtractor.Core.Runtime;

/// <summary>
/// One process-wide concurrency budget. ProcessorCount is the number of logical processors available
/// to this process, including OS/container limits, rather than the machine's advertised physical cores.
/// Caps bound OCR bitmap memory and avoid excessive connections to public financial sources.
/// </summary>
public sealed record ProcessingParallelism
{
    public static ProcessingParallelism Current { get; } = ForProcessorCount(Environment.ProcessorCount);

    public int LogicalProcessors { get; }
    public int PdfWorkers { get; }
    public int OcrWorkers { get; }
    public int DownloadWorkers { get; }
    public int SourceWorkers { get; }

    private ProcessingParallelism(int logicalProcessors)
    {
        LogicalProcessors = Math.Max(1, logicalProcessors);
        PdfWorkers = Math.Clamp(LogicalProcessors / 2, 1, 8);
        OcrWorkers = Math.Min(PdfWorkers, 6);
        DownloadWorkers = Math.Clamp(LogicalProcessors, 2, 12);
        SourceWorkers = Math.Clamp(LogicalProcessors / 4, 1, 4);
    }

    public static ProcessingParallelism ForProcessorCount(int logicalProcessors) => new(logicalProcessors);
}
