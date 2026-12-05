using Microsoft.AspNetCore.Http.HttpResults;
using Inventory.InventorySchema;
using Model.Product;
using OrderEngine.DisruptorEngine;
using System.Security.Claims;
using Microsoft.VisualBasic;



namespace Endpoints;

public sealed record CreateOrderRequest(int ProductId, int Quantity, decimal Price);

public sealed record OrderAcceptedResponse(long OrderId, string Status);

public sealed record OrderCancellationResponse(long OrderId, string Status);

public sealed record OrderSummaryResponse(
    long OrderId,
    int ProductId,
    int Quantity,
    decimal Price,
    long Timestamp,
    string Status);

public sealed record ProductResponse(
    int Id,
    string Name,
    string Category,
    string Type,
    int Stock,
    decimal Price,
    string? Description,
    IReadOnlyDictionary<string, string> Specs);

public static class OrderEndpoints
{
   
    public static void MapOrderEndpoints(this WebApplication app)
    {
         var inventory = app.Services.GetRequiredService<InventorySchema>();
        var api = app.MapGroup("/api")
            .RequireAuthorization()
            .WithTags("Orders");

        api.MapGet("/products", () =>
                TypedResults.Ok(inventory.GetProducts().Select(ToProductResponse).ToArray()))
            .WithName("GetProducts")
            .WithSummary("List products and available stock");
        

        api.MapGet("/claims", (ClaimsPrincipal user) =>
            user.Claims.Select(c => new { c.Type, c.Value }))
            .RequireAuthorization();




        api.MapPost("/orders",
                Results<Accepted<OrderAcceptedResponse>, BadRequest<string>> (
                    CreateOrderRequest request,
                    Microsoft.AspNetCore.Http.HttpContext context,
                    ClaimsPrincipal user,
                    DisruptorEngine engine) =>
                {
                    if (request.ProductId <= 0 ||
                        request.Quantity <= 0 ||
                        request.Price < 0)
                    {
                        return TypedResults.BadRequest(
                            "ProductId and Quantity must be positive; Price cannot be negative.");
                    }
                    var orderId = engine.PublishOrder(
                        user.Identity!.Name!,
                        request.ProductId,
                        request.Quantity,
                        request.Price);

                    return TypedResults.Accepted(
                        uri: (string?)null,
                        value: new OrderAcceptedResponse(orderId, "INITIALIZED"));
                })
            .WithName("CreateOrder")
            .WithSummary("Submit an order for processing")
            .WithDescription("Publishes the order to the order engine and returns its generated ID.");

        api.MapPost("/orders/{orderId:long}/cancel",
                Results<Accepted<OrderCancellationResponse>, NotFound> (
                    long orderId,
                    ClaimsPrincipal user,
                    OrderCancellation cancellation) =>
                {
                    if (!cancellation.PublishCancellation(user.Identity!.Name!, orderId))
                        return TypedResults.NotFound();

                    return TypedResults.Accepted(
                        uri: (string?)null,
                        value: new OrderCancellationResponse(orderId, "CANCELLED"));
                })
            .WithName("CancelOrder")
            .WithSummary("Cancel a reserved order");

            api.MapGet("/orders",
                (ClaimsPrincipal user, InventorySchema inventory) =>
                    TypedResults.Ok(inventory.GetOrdersForUser(user.Identity!.Name!)
                        .Select(order => new OrderSummaryResponse(
                            order._orderId,
                            order._productId,
                            order._qty,
                            order._price,
                            order._timeStamp,
                            order._state.ToString()))
                        .ToArray()))
            .WithName("GetMyOrders")
            .WithSummary("Get orders for the authenticated user");
    }

    internal static ProductResponse ToProductResponse(Product product) => new(
        product._Id,
        product._Name,
        product._Category,
        product._Type,
        product._Qty,
        product._Price,
        product._Description,
        ParseSpecs(product._Specs));

    private static IReadOnlyDictionary<string, string> ParseSpecs(string? specs)
    {
        return (specs ?? string.Empty)
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(spec => spec.Split('=', 2, StringSplitOptions.TrimEntries))
            .Where(parts => parts.Length == 2)
            .ToDictionary(parts => parts[0], parts => parts[1]);
    }
}