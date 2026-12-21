using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    // This is purposely test-only. The desktop app never launches an SDK or
    // executes code from a brief. Only the canonical built-in source reaches
    // this isolated compiler, even if a worker supplied an invalid edit.
    private const string JudgeProgram = """
        using System;
        using System.IO;
        using System.Linq;
        using System.Text.Json;
        var tests = JsonSerializer.Deserialize<Test[]>(File.ReadAllBytes("cases.json"))!;
        var results = tests.Select(t =>
        {
            var data = Enumerable.Range(0, t.Count).Select(i => t.Start + i * t.Stride).ToArray();
            // Independent oracle based on page membership, without Skip/Take.
            var expected = data.Where((_, index) => index / t.Size == t.Page - 1).ToArray();
            var actual = Pagination.Rows(data, t.Page, t.Size);
            return new { t.Id, Expected = expected, Actual = actual };
        }).ToArray();
        Console.WriteLine(JsonSerializer.Serialize(results));
        return results.All(r => r.Expected.SequenceEqual(r.Actual)) ? 0 : 10;
        record Test(string Id, int Count, int Page, int Size, int Start, int Stride);
        """;
    private const string JudgeProject = """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <OutputType>Exe</OutputType>
            <TargetFramework>net10.0</TargetFramework>
            <UseAppHost>false</UseAppHost>
            <NuGetAudit>false</NuGetAudit>
            <UseSharedCompilation>false</UseSharedCompilation>
            <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
          </PropertyGroup>
        </Project>
        """;
    private sealed record JudgeEvidence(string SourceHash, int Exit, int ProcessId, int Milliseconds, PageOutcome[] Cases)
    {
        public int Passed => Cases.Count(c => c.Passed);
        public string[] Failures => Cases.Where(c => !c.Passed).Select(c => c.Id).ToArray();
    }

    private static async Task<JudgeEvidence> CompileAndCheck(PageContract contract, PageChange change, string root)
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, "judge", change.ToString())).FullName;
        if (Directory.EnumerateFileSystemEntries(folder).Any()) throw new InvalidOperationException("Judge directory reused.");
        var source = contract.ProgramFor(change);
        File.WriteAllText(Path.Combine(folder, "Pagination.cs"), source);
        File.WriteAllText(Path.Combine(folder, "Program.cs"), JudgeProgram);
        File.WriteAllText(Path.Combine(folder, "Acceptance.csproj"), JudgeProject);
        File.WriteAllText(Path.Combine(folder, "cases.json"), JsonSerializer.Serialize(contract.Cases, Store.Compact));
        File.WriteAllText(Path.Combine(folder, "NuGet.Config"), "<configuration><packageSources><clear/></packageSources></configuration>");
        var dotnet = Path.GetFullPath("../../../dotnet.exe", RuntimeEnvironment.GetRuntimeDirectory());
        if (!File.Exists(dotnet)) throw new InvalidOperationException("A local .NET 10 SDK is required for --check-collaboration.");
        async Task<(int Exit, int Id, string Output)> Executable(params string[] args)
        {
            var info = new ProcessStartInfo(dotnet)
            {
                WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8
            };
            foreach (var arg in args) info.ArgumentList.Add(arg);
            info.Environment["DOTNET_CLI_HOME"] = Path.Combine(root, "sdk-home");
            info.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
            info.Environment["DOTNET_GENERATE_ASPNET_CERTIFICATE"] = "false";
            info.Environment["DOTNET_NOLOGO"] = "1";
            info.Environment["DOTNET_SKIP_FIRST_TIME_EXPERIENCE"] = "1";
            info.Environment["NUGET_PACKAGES"] = Path.Combine(root, "empty-feed");
            using var process = Process.Start(info)!;
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(90)); }
            catch { if (!process.HasExited) process.Kill(entireProcessTree: true); throw; }
            if (process.ExitCode is not (0 or 10)) throw new Exception("Local validation failed. " + await output + await error);
            return (process.ExitCode, process.Id, await output);
        }
        var timer = Stopwatch.StartNew();
        var build = await Executable("build", "Acceptance.csproj", "-c", "Release", "--disable-build-servers",
            "-p:RestoreConfigFile=" + Path.Combine(folder, "NuGet.Config"), "-p:ImportDirectoryBuildProps=false",
            "-p:ImportDirectoryBuildTargets=false");
        if (build.Exit != 0) throw new InvalidOperationException("Unexpected compiler exit.");
        var judge = await Executable(Path.Combine(folder, "bin", "Release", "net10.0", "Acceptance.dll"));
        var result = JsonSerializer.Deserialize<PageOutcome[]>(judge.Output)!;
        var expected = contract.Evaluate(change);
        if (result.Length != contract.Cases.Count || result.Zip(expected).Any(r => r.First.Id != r.Second.Id ||
            !r.First.Expected.SequenceEqual(r.Second.Expected) || !r.First.Actual.SequenceEqual(r.Second.Actual)) ||
            (judge.Exit == 0) != result.All(c => c.Passed))
            throw new InvalidDataException("Compiled results disagree with the built-in checker.");
        return new(CallFacts.Digest(source), judge.Exit, judge.Id, (int)timer.ElapsedMilliseconds, result);
    }
}
