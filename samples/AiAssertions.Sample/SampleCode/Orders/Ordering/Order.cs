namespace AiAssertions.Sample.SampleCode.Orders.Ordering;

internal sealed class Order
{
    public Order(int itemCount)
    {
        if (itemCount < 1)
            throw new ArgumentOutOfRangeException(nameof(itemCount), "An order must contain at least one item.");

        ItemCount = itemCount;
    }

    public int ItemCount { get; }
}
