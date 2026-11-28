using System.Diagnostics;
using FridgeFork.Api.IntegrationTests.Hosting;

namespace FridgeFork.Api.IntegrationTests.Contact;

/// <summary>
/// The contact inboxes are checked at start-up (<c>Contact:GeneralInbox</c>, <c>Contact:PartnersInbox</c>): a value that is
/// not one plain e-mail address stops the API from starting.
/// <para>
/// Program.cs catches a start-up failure, logs it as fatal and returns exit code 1, so an in-process host would hide it.
/// These tests therefore run the built API (the copy of <c>FridgeFork.Api.dll</c> next to the test assembly) as a child
/// process in the Testing environment, with one bad setting through the environment, and check the exit code and the log.
/// No database and no network: the process never gets as far as listening.
/// </para>
/// </summary>
[Trait("DbGroup", "NonDb")]
public sealed class ContactInboxStartUpTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(120);

    private static async Task<(int ExitCode, string Output)> RunApiAsync(IReadOnlyDictionary<string, string> environment)
    {
        var token = TestContext.Current.CancellationToken;
        var apiDll = Path.Combine(AppContext.BaseDirectory, "FridgeFork.Api.dll");
        File.Exists(apiDll).ShouldBeTrue("the API assembly is copied next to the test assembly by the project reference");

        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = AppContext.BaseDirectory,
        };
        start.ArgumentList.Add(apiDll);
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Testing";
        start.Environment["DOTNET_ENVIRONMENT"] = "Testing";
        foreach (var (key, value) in environment)
        {
            start.Environment[key.Replace(":", "__", StringComparison.Ordinal)] = value;
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException("The API process did not start.");
        var stdout = process.StandardOutput.ReadToEndAsync(token);
        var stderr = process.StandardError.ReadToEndAsync(token);

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(Limit);
        try
        {
            await process.WaitForExitAsync(limit.Token);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail("The API kept running with an invalid contact inbox; it should have refused to start.");
        }

        return (process.ExitCode, await stdout + Environment.NewLine + await stderr);
    }

    [Theory]
    [InlineData("Contact:GeneralInbox", "FridgeFork <info@fridgefork.com>")]
    [InlineData("Contact:GeneralInbox", "not-an-address")]
    [InlineData("Contact:GeneralInbox", "info@fridgefork.com\r\nBcc: spy@example.com")]
    [InlineData("Contact:PartnersInbox", "Partners <partners@fridgefork.com>")]
    [InlineData("Contact:PartnersInbox", "a@b@c")]
    [InlineData("Contact:PartnersInbox", " ")]
    public async Task AnInboxThatIsNotOnePlainAddress_StopsTheApiFromStarting(string key, string value)
    {
        var (exitCode, output) = await RunApiAsync(new Dictionary<string, string> { [key] = value });

        exitCode.ShouldNotBe(0);
        output.ShouldContain("Contact:GeneralInbox and Contact:PartnersInbox must each be one plain e-mail address.");
    }
}
