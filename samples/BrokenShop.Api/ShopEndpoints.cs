using BrokenShop.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace BrokenShop.Api;

public static class ShopEndpoints
{
    public static void MapShopEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/orders/year/{year:int}", async (int year, ShopContext db, CancellationToken ct) =>
            await ShopQueries.OrdersInYear(db, year).ToListAsync(ct));

        app.MapGet("/orders/status/{status}", async (string status, ShopContext db, CancellationToken ct) =>
            await ShopQueries.OrdersWithStatus(db, status).ToListAsync(ct));

        app.MapGet("/customers/search", async (string email, ShopContext db, CancellationToken ct) =>
            await ShopQueries.CustomersByEmail(db, email).ToListAsync(ct));

        app.MapGet("/customers/{id:int}/orders", async (int id, ShopContext db, CancellationToken ct) =>
        {
            var orders = await ShopQueries.OrdersOfCustomer(db, id).ToListAsync(ct);
            var rows = new List<CustomerOrderRow>();
            foreach (var order in orders)
            {
                // MISTAKE: one query per order (N+1). A Select with Lines.Count() would fetch
                // every count in the same round trip.
                var lineCount = await ShopQueries.LinesOfOrder(db, order.Id).CountAsync(ct);
                rows.Add(new CustomerOrderRow(order.Id, order.CreatedAt, order.Total, lineCount));
            }

            return rows;
        });
    }
}
