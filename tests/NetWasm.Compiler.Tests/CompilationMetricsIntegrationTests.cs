// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using System.Collections.Immutable;
using Microsoft.Extensions.DependencyInjection;
using NetWasm.Compiler.Core;
using NetWasm.Compiler.Diagnostics;
using NetWasm.Compiler.Metadata;
using NetWasm.TestInfrastructure;

namespace NetWasm.Compiler.Tests;

public sealed class CompilationMetricsIntegrationTests
{
    [Fact]
    public void SingleWorkerCompilationExercisesTheSerialPipeline()
    {
        using var assets = TestAssets.Create();
        var assembly = assets.CompileSource(
            "SingleWorkerCompilation",
            """
            namespace SingleWorkerCompilation;

            public static class EntryPoint
            {
                public static T Identity<T>(T value) => value;
                public static int Run(int value) => Identity(value);
            }
            """);
        var services = new ServiceCollection().AddNetWasmCompiler();
        services.AddSingleton(new CompilerParallelism(1));
        using var provider = services.BuildServiceProvider();
        var options = new CompilerOptions(
            assembly,
            [assets.CoreLib],
            "SingleWorkerCompilation.EntryPoint",
            "Run",
            []);

        var result = provider.GetRequiredService<INetWasmCompiler>()
            .Compile(options);

        Assert.NotEmpty(result.ApplicationModule);
    }

    [Fact]
    public void RealCompilationReportsEveryStageAndReconcilesTotal()
    {
        using var assets = TestAssets.Create();
        var services = new ServiceCollection().AddNetWasmCompiler();
        var progress = new RecordingProgressReporter();
        services.AddSingleton<ICompilerProgressReporter>(progress);
        using var provider = services.BuildServiceProvider();
        var observer = new RecordingObserver();
        var options = CompilerTestSupport.Options(assets, []) with
        {
            MetricsObserver = observer,
        };

        var result = provider.GetRequiredService<INetWasmCompiler>().Compile(options);

        Assert.NotEmpty(result.ApplicationModule);
        var report = Assert.Single(observer.Reports);
        Assert.Equal(CompilerMetricsOutcome.Succeeded, report.Outcome);
        Assert.Null(report.FailedStage);
        // A full compile: the early cutoff is tried only by a module compile that keeps its units.
        Assert.Equal(FullCompileStages(), report.Stages.Select(stage => stage.Stage));
        Assert.Equal(
            report.StageDuration,
            report.Stages.Aggregate(TimeSpan.Zero, (total, stage) => total + stage.Duration));
        Assert.InRange(
            Math.Abs(report.UnattributedDuration.Ticks),
            0,
            TimeSpan.FromMilliseconds(1).Ticks);
        Assert.Equal(report.TotalDuration - report.StageDuration, report.UnattributedDuration);
        Assert.True(report.Stages.Single(stage =>
            stage.Stage == CompilerMetricStage.LoweringAndEmission)
            .Counters["moduleBytes"] > 0);
        Assert.Equal(Enum.GetValues<CompilerProgressStage>().Where(stage => stage != CompilerProgressStage.Failed),
            progress.Stages);
    }

    // A module compile that keeps its units tries the early cutoff after preparation. The first
    // has no earlier compile to patch, so the cutoff declines and the compile runs in full; the
    // next, with nothing edited, is served by the cutoff and ends with it.
    [Fact]
    public void AModuleCompileReportsTheEarlyCutoffWhereItTriesIt()
    {
        using var assets = TestAssets.Create();
        using var provider = new ServiceCollection().AddNetWasmCompiler().BuildServiceProvider();
        var compiler = provider.GetRequiredService<INetWasmModuleCompiler>();
        var options = CompilerTestSupport.Options(assets, []) with
        {
            Optimization = NetWasm.Compiler.ComponentModel.FinalWasmOptimization.O0,
            IntermediateOutputPath = Path.Combine(assets.Directory, "obj"),
            CompiledUnits = true,
        };
        var declined = new RecordingObserver();
        var served = new RecordingObserver();

        Assert.False(compiler.Compile(options with { MetricsObserver = declined }).PatchedLastCompile);
        Assert.True(compiler.Compile(options with { MetricsObserver = served }).PatchedLastCompile);

        var full = FullCompileStages();
        full.Insert(full.IndexOf(CompilerMetricStage.Analysis), CompilerMetricStage.EarlyCutoff);
        var fullReport = Assert.Single(declined.Reports);
        Assert.Equal(CompilerMetricsOutcome.Succeeded, fullReport.Outcome);
        Assert.Equal(full, fullReport.Stages.Select(stage => stage.Stage));
        var servedReport = Assert.Single(served.Reports);
        Assert.Equal(CompilerMetricsOutcome.Succeeded, servedReport.Outcome);
        Assert.Equal(
            [
                CompilerMetricStage.Initialization,
                CompilerMetricStage.Metadata,
                CompilerMetricStage.Preparation,
                CompilerMetricStage.EarlyCutoff,
            ],
            servedReport.Stages.Select(stage => stage.Stage));
        Assert.True(servedReport.Stages[^1].Counters["moduleBytes"] > 0);
        Assert.Equal(
            servedReport.StageDuration,
            servedReport.Stages.Aggregate(TimeSpan.Zero, (total, stage) => total + stage.Duration));
    }

    [Fact]
    public void FailedCompilationReportsCompletedPrefixAndFailureWork()
    {
        using var assets = TestAssets.Create();
        using var provider = new ServiceCollection()
            .AddNetWasmCompiler()
            .BuildServiceProvider();
        var observer = new RecordingObserver();
        var options = CompilerTestSupport.Options(assets, []) with
        {
            EntryTypeName = "Missing.Entry.Type",
            MetricsObserver = observer,
        };

        Assert.ThrowsAny<Exception>(() =>
            provider.GetRequiredService<INetWasmCompiler>().Compile(options));

        var report = Assert.Single(observer.Reports);
        Assert.Equal(CompilerMetricsOutcome.Failed, report.Outcome);
        Assert.Equal("entry", report.FailedStage);
        Assert.Equal(CompilerMetricStage.FailureReporting, report.Stages[^1].Stage);
        Assert.Equal(
            report.StageDuration,
            report.Stages.Aggregate(TimeSpan.Zero, (total, stage) => total + stage.Duration));
        Assert.InRange(
            Math.Abs(report.UnattributedDuration.Ticks),
            0,
            TimeSpan.FromMilliseconds(1).Ticks);
    }

    [Fact]
    public void CanceledCompilationReportsCanceledOutcome()
    {
        using var assets = TestAssets.Create();
        var services = new ServiceCollection().AddNetWasmCompiler();
        services.AddSingleton<IMetadataCompilationLoader>(new CancelingMetadataLoader());
        using var provider = services.BuildServiceProvider();
        var observer = new RecordingObserver();
        var options = CompilerTestSupport.Options(assets, []) with
        {
            MetricsObserver = observer,
        };

        Assert.Throws<OperationCanceledException>(() =>
            provider.GetRequiredService<INetWasmCompiler>().Compile(options));

        var report = Assert.Single(observer.Reports);
        Assert.Equal(CompilerMetricsOutcome.Canceled, report.Outcome);
        Assert.Equal("metadata", report.FailedStage);
        Assert.Equal(CompilerMetricStage.FailureReporting, report.Stages[^1].Stage);
    }

    // The stages a full compile reports, in order: every stage but the early cutoff and failure reporting.
    private static List<CompilerMetricStage> FullCompileStages() =>
        Enum.GetValues<CompilerMetricStage>().Where(stage =>
            stage is not CompilerMetricStage.FailureReporting and not CompilerMetricStage.EarlyCutoff).ToList();

    private sealed class RecordingObserver : ICompilerMetricsObserver
    {
        public List<CompilerMetricsReport> Reports { get; } = [];

        public void Report(CompilerMetricsReport report) => Reports.Add(report);
    }

    private sealed class RecordingProgressReporter : ICompilerProgressReporter
    {
        public List<CompilerProgressStage> Stages { get; } = [];

        public void Report(CompilerProgressStage stage) => Stages.Add(stage);
    }

    private sealed class CancelingMetadataLoader : IMetadataCompilationLoader
    {
        IMetadataCompilationLease IMetadataCompilationLoader.Load(
            string entryAssemblyPath,
            IEnumerable<string> referencePaths,
            ImmutableDictionary<string, string>? aliases,
            IEnumerable<string>? metadataReferencePaths,
            IEnumerable<string>? originalContractReferencePaths,
            NetWasm.Compiler.Core.NativeInterop.INativeImportBinder? nativeBinding,
            NetWasm.Compiler.Core.NativeInterop.INativeVariadicCallPlanner? nativeVariadics,
            NetWasm.Compiler.Core.JavaScriptImportBinding? javaScriptBinding) =>
            throw new OperationCanceledException();
    }
}
