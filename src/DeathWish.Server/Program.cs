using DeathWish.Server;

ServerOptions options;
try
{
    options = ServerOptionsLoader.Load(args);
}
catch (Exception exception) when (exception is ArgumentException or FormatException or IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine($"Server configuration error: {exception.Message}");
    return 1;
}

using var cancellation = new CancellationTokenSource();
ConsoleCancelEventHandler cancelHandler = (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    cancellation.Cancel();
};
Console.CancelKeyPress += cancelHandler;

try
{
    const string TEST_LIFETIME_VARIABLE = "DEATHWISH_TEST_LIFETIME_STDIN";
    bool isOwnedByTestRunner = Environment.GetEnvironmentVariable(TEST_LIFETIME_VARIABLE) == "1";
    if (isOwnedByTestRunner && !Console.IsInputRedirected)
    {
        throw new InvalidOperationException($"{TEST_LIFETIME_VARIABLE} requires a redirected input pipe.");
    }
    var server = new GameServer(options);
    Task run = server.RunAsync(cancellation.Token);
    if (isOwnedByTestRunner)
    {
        // Only the launcher holds the write end. EOF covers both normal teardown and launcher exit.
        Task runnerClosed = Task.Run(WaitForInputClose);
        if (await Task.WhenAny(run, runnerClosed) == runnerClosed)
        {
            await cancellation.CancelAsync();
        }
    }
    await run;
    return 0;
}
catch (Exception exception)
{
    Console.Error.WriteLine(exception);
    return 1;
}
finally
{
    Console.CancelKeyPress -= cancelHandler;
}

static void WaitForInputClose()
{
    using Stream input = Console.OpenStandardInput();
    try
    {
        input.CopyTo(Stream.Null);
    }
    catch (IOException)
    {
        // A broken input pipe also means the owning launcher has exited.
    }
}
