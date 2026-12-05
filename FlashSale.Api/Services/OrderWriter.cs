
using OrderMessage.OrderEvent;
using Model.ServicesHandler;




public class OrderWriter: ServiceHandler
{
    
    private readonly string _filepath = "./Data/Orders.csv";
    
    private readonly StreamWriter _writer;

    public OrderWriter()
    {
          Directory.CreateDirectory(
            Path.GetDirectoryName(Path.GetFullPath(_filepath))!
        );
        
        var writeHeader = !File.Exists(_filepath) || new FileInfo(_filepath).Length == 0;
        _writer = new StreamWriter(_filepath, append: true);

        if (writeHeader)
        {
            _writer.WriteLine("OrderId,UserId,ProductId,Quantity,Price,Timestamp,Status");
            _writer.Flush();
        }
    }

    public ValueTask HandleAsync(OrderEvent data, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        _writer.WriteLine(string.Join(",",
                data._orderId,
            FormatCsvField(data._userId),
                data._productId,
                data._qty,
                data._price,
                data._timeStamp,
                data._state
            ));
        _writer.Flush();
      
        return ValueTask.CompletedTask;
    }

    private static string FormatCsvField(string value)
    {
        if (value.IndexOfAny([',', '"', '\r', '\n']) < 0)
            return value;

        return $"\"{value.Replace("\"", "\"\"")}\"";
    }

  
    
}