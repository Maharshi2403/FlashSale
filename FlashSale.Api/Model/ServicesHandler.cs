
using OrderMessage.OrderEvent;


namespace Model.ServicesHandler;



// handler definition
public interface ServiceHandler
{
    ValueTask HandleAsync(
        OrderEvent data,
        CancellationToken cancellationToken
    );
}




