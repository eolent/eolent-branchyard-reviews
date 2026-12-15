namespace Shop.Coupons;

/// <summary>A coupon; <see cref="ExpiresAtUtc"/> is in UTC.</summary>
public sealed record Coupon(string Code, DateTime ExpiresAtUtc)
{
    public bool IsExpired() => DateTime.Now > ExpiresAtUtc;
}
