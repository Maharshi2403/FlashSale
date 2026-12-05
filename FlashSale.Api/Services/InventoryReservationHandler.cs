using System.Threading.Tasks.Dataflow;
using Disruptor;
using Inventory.InventorySchema;
using OrderChanel.ServiceChannel;
using OrderMessage.OrderEvent;



public  class InventoryReservationHandler: IEventHandler<OrderEvent>
{
    
    private InventorySchema _inventory;
    private ServiceChannel _channel;
    public InventoryReservationHandler(InventorySchema inventorySchema, ServiceChannel channel )
    {
        _inventory = inventorySchema;

        _channel = channel;

    }

    public  void OnEvent(OrderEvent data,long sequence, bool endOfBatch)
    {
        var token = _inventory.TryReserv(data);

        if (token is not null)
        {
            data._reservation = token;
            data._state = OrderState.RESERVED;
            var orderSnapshot = new OrderEvent(
                data._productId,
                data._qty,
                data._userId,
                data._reservation,
                data._state,
                data._orderId,
                data._timeStamp)
            {
                _price = data._price
            };
            // write order into channel, channel process additional services to complete these order
            if (!_channel.Writer.TryWrite(orderSnapshot))
            {
                Console.Error.WriteLine($"Unable to queue order {data._orderId} for processing.");
            }
            
            return;
        }


        data._state = OrderState.FAILED;
        


    }

}

