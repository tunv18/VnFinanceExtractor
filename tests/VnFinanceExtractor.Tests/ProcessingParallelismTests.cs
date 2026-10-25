using VnFinanceExtractor.Core.Runtime;

namespace VnFinanceExtractor.Tests;

public class ProcessingParallelismTests
{
    [Theory]
    [InlineData(1, 1, 1, 2, 1)]
    [InlineData(2, 1, 1, 2, 1)]
    [InlineData(4, 2, 2, 4, 1)]
    [InlineData(8, 4, 4, 8, 2)]
    [InlineData(16, 8, 6, 12, 4)]
    [InlineData(32, 8, 6, 12, 4)]
    public void Budgets_Scale_Within_Cpu_Memory_And_Public_Source_Limits(int cpu, int pdf, int ocr, int download, int source)
    {
        var budget = ProcessingParallelism.ForProcessorCount(cpu);
        Assert.Equal(cpu, budget.LogicalProcessors);
        Assert.Equal(pdf, budget.PdfWorkers);
        Assert.Equal(ocr, budget.OcrWorkers);
        Assert.Equal(download, budget.DownloadWorkers);
        Assert.Equal(source, budget.SourceWorkers);
        Assert.InRange(budget.OcrWorkers, 1, budget.PdfWorkers);
        Assert.True(budget.PdfWorkers <= cpu);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Invalid_Cpu_Count_Falls_Back_To_A_Single_Cpu_Worker(int cpu)
    {
        var budget = ProcessingParallelism.ForProcessorCount(cpu);
        Assert.Equal(1, budget.LogicalProcessors);
        Assert.Equal(1, budget.PdfWorkers);
        Assert.Equal(1, budget.OcrWorkers);
    }
}
