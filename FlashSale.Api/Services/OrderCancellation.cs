using Disruptor;
using OrderMessage.OrderEvent;
using Inventory.InventorySchema;
using Microsoft.VisualBasic;
using Model.ServicesHandler;
using System.Diagnostics.Eventing.Reader;
using OrderChanel.ServiceChannel;



public class OrderCancellation
{
    private readonly InventorySchema _inventorySchema;

    private readonly ServiceChannel _channel; 

    public OrderCancellation(ServiceChannel channel, InventorySchema inventorySchema)
    {
        _inventorySchema = inventorySchema;

        _channel = channel;
        
    }



    public bool PublishCancellation(string userId, long orderId)
    {
        if (!_inventorySchema.TryRelease(userId, orderId, out var order) || order is null)
            return false;

        order._state = OrderState.CANCELLED;
        if (!_channel.Writer.TryWrite(order))
        {
            Console.WriteLine($"Channel not accepting order cancellation for order {order._orderId}");
        }

        return true;
    }


    

    
    
}
