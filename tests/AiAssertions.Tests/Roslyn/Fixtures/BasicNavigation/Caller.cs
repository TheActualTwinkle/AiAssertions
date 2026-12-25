namespace Navigation;

public sealed class Caller
{
    public void Run(IWorker worker) =>
        worker.Work();
}
