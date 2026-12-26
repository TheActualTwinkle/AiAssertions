namespace App;

public sealed class Caller
{
    public void Run(Contracts.IWorker worker) =>
        worker.Work();
}
