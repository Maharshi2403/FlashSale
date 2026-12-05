using System.Collections.Concurrent;
using Model.Product;
using Sylvan.Data;
using Sylvan.Data.Csv;
using System.Linq;
using System.ComponentModel;
using System.Text;
using Microsoft.Extensions.ObjectPool;
using OrderMessage.OrderEvent;
using Microsoft.AspNetCore.Http.HttpResults;


namespace Inventory.InventorySchema;

public enum ProductUpdateResult
{
    Updated,
    NotFound,
    InvalidStock
}

public class InventorySchema
{
    // Inventory
    public readonly ConcurrentDictionary<int,Product> _inventory;
    
    public readonly ConcurrentDictionary<string, ConcurrentDictionary<long, OrderEvent>> _orders = new();

    public InventorySchema()
    {

        _inventory = new();
        PopulateInventory(null);
    }


// Populate inventory from CSV file
    public void PopulateInventory(List<Product>? productList)
    {
        if(productList is null)
        {
            Console.WriteLine("Populating inventory using Data/inventory.csv");

            using var _reader = CsvDataReader.Create("./Data/inventory.csv");

            IEnumerable<Product> records = _reader.GetRecords<Product>();

          
            
            foreach(var record in records)
            {
                _inventory[record._Id] = record;
                Console.WriteLine(record._Specs);
                 
            }  

        }
    }
    
    // reserv stock in inventory

    public string? TryReserv(OrderEvent data)
    {
        if (data._qty <= 0)
            return null;

        while (true)
        {
            if (!_inventory.TryGetValue(data._productId, out var current))
                return null; // Product doesn't exist
                
            if (current._Qty < data._qty)
                return null; // Out of stock

            var updated = current.Clone();
            updated._Qty -= data._qty;

            if (_inventory.TryUpdate(data._productId, updated, current))
            {

                var reservation = $"{data._productId}-{DateTime.UtcNow.Ticks}";
                var userOrders = _orders.GetOrAdd(
                    data._userId,
                    static _ => new ConcurrentDictionary<long, OrderEvent>());
                var orderSnapshot = new OrderEvent(
                    data._productId,
                    data._qty,
                    data._userId,
                    data._reservation ?? string.Empty,
                    data._state,
                    data._orderId,
                    data._timeStamp)
                {
                    _price = data._price
                };

                orderSnapshot._reservation = reservation;

                orderSnapshot._state = OrderState.RESERVED;
                userOrders[data._orderId] = orderSnapshot;
                return reservation; // Reservation token
            }
                 
        }


    } 


    // release reservation 

    public bool TryRelease(string userId, long orderId, out OrderEvent? releasedOrder)
    {
        if (!_orders.TryGetValue(userId, out var userOrders) ||
            !userOrders.TryGetValue(orderId, out var order) ||
            !_inventory.TryGetValue(order._productId, out var current))
        {
            releasedOrder = null;
            return false;
        }

        if (!userOrders.TryRemove(orderId, out releasedOrder))
            return false;

        while (true)
        {
            var update = current.Clone();
            update._Qty += releasedOrder._qty;

            if (_inventory.TryUpdate(releasedOrder._productId, update, current))
                return true;

            if (!_inventory.TryGetValue(releasedOrder._productId, out current))
                break;
        }

        return false;
    }

    public OrderEvent[] GetOrdersForUser(string userId)
    {
        return _orders.TryGetValue(userId, out var userOrders)
            ? userOrders.Values.ToArray()
            : Array.Empty<OrderEvent>();
    }

    public Product[] GetProducts()
    {
        return _inventory.Values.OrderBy(product => product._Id).ToArray();
    }

    public OrderEvent[] GetAllOrders()
    {
        return _orders.Values
            .SelectMany(userOrders => userOrders.Values)
            .OrderByDescending(order => order._orderId)
            .ToArray();
    }

    // Admin restock / price change while the sale is live. Uses the same compare-and-swap
    // as TryReserv, so it never overwrites a reservation made between the read and the write.
    // Stock is adjusted by a delta rather than set, for the same reason.
    public ProductUpdateResult TryUpdateProduct(int productId, int stockDelta, decimal? price, out Product? product)
    {
        while (true)
        {
            if (!_inventory.TryGetValue(productId, out var current))
            {
                product = null;
                return ProductUpdateResult.NotFound;
            }

            var newQty = (long)current._Qty + stockDelta;
            if (newQty < 0 || newQty > int.MaxValue)
            {
                product = current;
                return ProductUpdateResult.InvalidStock;
            }

            var updated = current.Clone();
            updated._Qty = (int)newQty;
            if (price is not null)
                updated._Price = price.Value;

            if (_inventory.TryUpdate(productId, updated, current))
            {
                product = updated;
                return ProductUpdateResult.Updated;
            }
        }
    }


    

    
    

}




