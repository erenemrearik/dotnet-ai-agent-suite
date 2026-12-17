using BrokenShop.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace BrokenShop.Api;

public sealed record OrderRow(int Id, DateTime CreatedAt, string Status, decimal Total);

public sealed record CustomerRow(int Id, string FullName, string Email);

public sealed record CustomerOrderRow(int Id, DateTime CreatedAt, decimal Total, int Lines);

/// <summary>
/// The queries the endpoints run, in full: filters, projections and limits. Each one has a mistake
/// left in on purpose; the comment says which, and what EfSqlGuard should report for it.
/// </summary>
public static class ShopQueries
{
    /// <summary>
    /// MISTAKE: <c>CreatedAt.Year</c> becomes <c>DATEPART(year, CreatedAt)</c>, which no index can
    /// seek, and nothing limits how many rows come back. Expect a scan of Orders.
    /// </summary>
    public static IQueryable<OrderRow> OrdersInYear(ShopContext db, int year) =>
        db.Orders
            .Where(o => o.CreatedAt.Year == year)
            .Select(o => new OrderRow(o.Id, o.CreatedAt, o.Status, o.Total));

    /// <summary>
    /// MISTAKE: Status has no index, so this scans Orders. Expect a missing-index suggestion.
    /// The results are also tracked although the endpoint only reads them.
    /// </summary>
    public static IQueryable<Order> OrdersWithStatus(ShopContext db, string status) =>
        db.Orders.Where(o => o.Status == status).OrderByDescending(o => o.CreatedAt).Take(100);

    /// <summary>
    /// MISTAKE: <c>Contains</c> becomes <c>LIKE N'%...%'</c>; a leading wildcard cannot seek.
    /// </summary>
    public static IQueryable<CustomerRow> CustomersByEmail(ShopContext db, string text) =>
        db.Customers
            .Where(c => c.Email.Contains(text))
            .OrderBy(c => c.Id)
            .Select(c => new CustomerRow(c.Id, c.FullName, c.Email))
            .Take(50);

    /// <summary>The orders of one customer; fine on its own (CustomerId has an index).</summary>
    public static IQueryable<Order> OrdersOfCustomer(ShopContext db, int customerId) =>
        db.Orders.AsNoTracking().Where(o => o.CustomerId == customerId);

    /// <summary>
    /// The lines of one order. Fine on its own, but the customer orders endpoint counts them once
    /// per order: the N+1 pattern.
    /// </summary>
    public static IQueryable<OrderLine> LinesOfOrder(ShopContext db, int orderId) =>
        db.OrderLines.Where(l => l.OrderId == orderId);

    /// <summary>
    /// The SQL of each endpoint query with sample arguments, with DECLAREs for its parameters.
    /// The N+1 line count is left out: it ends in <c>CountAsync</c>, which EF Core cannot print,
    /// and a plan of one query would not show the loop anyway.
    /// </summary>
    public static IEnumerable<(string Name, string Sql)> Samples(ShopContext db)
    {
        yield return ("orders-in-year", OrdersInYear(db, 2026).ToQueryString());
        yield return ("orders-with-status", OrdersWithStatus(db, "Shipped").ToQueryString());
        yield return ("customers-by-email", CustomersByEmail(db, "42@").ToQueryString());
        yield return ("orders-of-customer", OrdersOfCustomer(db, 7).ToQueryString());
    }
}
