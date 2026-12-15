namespace Shop.Background;

public sealed class Poller(Func<CancellationToken, Task> poll)
{
    public async Task RunAsync(CancellationToken stopping)
    {
        try
        {
            while (!stopping.IsCancellationRequested)
            {
                await poll(stopping);
                await Task.Delay(TimeSpan.FromSeconds(30), stopping);
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            // The host is shutting down: the delay or the poll was cancelled on purpose, which is not an error.
        }
    }
}
