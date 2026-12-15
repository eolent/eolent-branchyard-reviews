namespace Shop.Orders;

public sealed record OrderRequest(int ProductId, int Quantity, string? Note = null)
{
    public const int MaxNoteLength = 200;

    public IEnumerable<string> Errors()
    {
        if (Quantity < 1)
        {
            yield return "Quantity must be at least 1.";
        }

        if (Note is { Length: > MaxNoteLength })
        {
            yield return $"The note may have at most {MaxNoteLength} characters.";
        }
    }
}
