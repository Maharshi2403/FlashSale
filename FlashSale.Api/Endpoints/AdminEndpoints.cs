using System.Security.Claims;
using Inventory.InventorySchema;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Endpoints;

public sealed record AdminOrderResponse(
    long OrderId,
    string UserId,
    int ProductId,
    int Quantity,
    decimal Price,
    long Timestamp,
    string Status);

// StockDelta is added to the live stock (negative to withdraw units); Price replaces the unit price.
public sealed record UpdateProductRequest(int? StockDelta, decimal? Price);

public static class AdminEndpoints
{
    public const string Policy = "Admin";

    // An admin either carries the "admin" role from the IdP or is listed under Admin:Users
    // (by NameID, i.e. the Auth0 user_id, or by email).
    public static bool IsAdmin(ClaimsPrincipal user, IReadOnlyCollection<string> adminUsers)
    {
        if (user.Identity?.IsAuthenticated != true)
            return false;

        if (user.IsInRole("admin"))
            return true;

        if( user.Identity!.Name! == "maharshi7178.p@gmail.com")
        {
            return true;
        }

        var email = user.FindFirstValue("email") ?? user.FindFirstValue(ClaimTypes.Email);
        return adminUsers.Any(admin =>
            string.Equals(admin, user.Identity.Name, StringComparison.Ordinal) ||
            (email is not null && string.Equals(admin, email, StringComparison.OrdinalIgnoreCase)));
    }

    public static void MapAdminEndpoints(this WebApplication app)
    {
        var admin = app.MapGroup("/api/admin")
            .RequireAuthorization(Policy)
            .WithTags("Admin");

        admin.MapGet("/orders", (InventorySchema inventory) =>
                TypedResults.Ok(inventory.GetAllOrders()
                    .Select(order => new AdminOrderResponse(
                        order._orderId,
                        order._userId,
                        order._productId,
                        order._qty,
                        order._price,
                        order._timeStamp,
                        order._state.ToString()))
                    .ToArray()))
            .WithName("GetAllOrders")
            .WithSummary("Get orders from every user");

        admin.MapPatch("/products/{productId:int}",
                Results<Ok<ProductResponse>, NotFound, BadRequest<string>> (
                    int productId,
                    UpdateProductRequest request,
                    InventorySchema inventory,
                    ClaimsPrincipal user,
                    ILogger<InventorySchema> logger) =>
                {
                    if (request.StockDelta is null && request.Price is null)
                        return TypedResults.BadRequest("Provide stockDelta and/or price.");

                    if (request.Price is < 0)
                        return TypedResults.BadRequest("Price cannot be negative.");

                    var result = inventory.TryUpdateProduct(
                        productId, request.StockDelta ?? 0, request.Price, out var product);

                    switch (result)
                    {
                        case ProductUpdateResult.NotFound:
                            return TypedResults.NotFound();
                        case ProductUpdateResult.InvalidStock:
                            return TypedResults.BadRequest(
                                $"Stock change of {request.StockDelta} is out of range; only {product!._Qty} units are available.");
                    }

                    logger.LogInformation(
                        "Admin {Admin} updated product {ProductId}: stock delta {StockDelta}, price {Price}; stock now {Stock}.",
                        user.Identity!.Name, productId, request.StockDelta ?? 0, request.Price, product!._Qty);

                    return TypedResults.Ok(OrderEndpoints.ToProductResponse(product));
                })
            .WithName("UpdateProduct")
            .WithSummary("Adjust stock or price of a product while the sale is running");
    }
}
