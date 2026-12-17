using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace BrokenShop.Api.Data;

public sealed class Customer
{
    public int Id { get; set; }

    public required string FullName { get; set; }

    public required string Email { get; set; }

    public ICollection<Order> Orders { get; } = [];
}

public sealed class Product
{
    public int Id { get; set; }

    public required string Name { get; set; }

    public decimal Price { get; set; }
}

public sealed class Order
{
    public int Id { get; set; }

    public int CustomerId { get; set; }

    public Customer? Customer { get; set; }

    public DateTime CreatedAt { get; set; }

    public required string Status { get; set; }

    public decimal Total { get; set; }

    public required string TrackingCode { get; set; }

    public ICollection<OrderLine> Lines { get; } = [];
}

public sealed class OrderLine
{
    public int Id { get; set; }

    public int OrderId { get; set; }

    public Order? Order { get; set; }

    public int ProductId { get; set; }

    public Product? Product { get; set; }

    public int Quantity { get; set; }

    public decimal UnitPrice { get; set; }
}

public sealed class ShopContext(DbContextOptions<ShopContext> options) : DbContext(options)
{
    public DbSet<Customer> Customers => Set<Customer>();

    public DbSet<Product> Products => Set<Product>();

    public DbSet<Order> Orders => Set<Order>();

    public DbSet<OrderLine> OrderLines => Set<OrderLine>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Customer>(customer =>
        {
            customer.Property(c => c.FullName).HasMaxLength(200).IsUnicode(false);
            customer.Property(c => c.Email).HasMaxLength(200);
        });
        modelBuilder.Entity<Product>(product =>
        {
            product.Property(p => p.Name).HasMaxLength(200);
            product.Property(p => p.Price).HasPrecision(10, 2);
        });
        modelBuilder.Entity<Order>(order =>
        {
            order.Property(o => o.Status).HasMaxLength(20);
            order.Property(o => o.Total).HasPrecision(12, 2);
            order.Property(o => o.TrackingCode).HasMaxLength(64);
            order.HasIndex(o => o.CreatedAt);
        });
        modelBuilder.Entity<OrderLine>().Property(l => l.UnitPrice).HasPrecision(10, 2);
    }
}

/// <summary>Lets <c>dotnet ef</c> build the context without starting the web host.</summary>
public sealed class ShopContextFactory : IDesignTimeDbContextFactory<ShopContext>
{
    public ShopContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<ShopContext>().UseSqlServer(ShopDatabase.DefaultConnectionString).Options);
}
