using System.Net.Mail;
using System.Net.Http.Json;
using System.Text.Encodings.Web;
using Model.ServicesHandler;
using OrderMessage.OrderEvent;

namespace Services.NotificationHandler;

public sealed class NotificationHandler : ServiceHandler
{
    private readonly HttpClient _httpClient;
    private readonly IConfiguration _configuration;
    private readonly ILogger<NotificationHandler> _logger;

    public NotificationHandler(
        HttpClient httpClient,
        IConfiguration configuration,
        ILogger<NotificationHandler> logger)
    {
        _httpClient = httpClient;
        _configuration = configuration;
        _logger = logger;
    }

    public async ValueTask HandleAsync(OrderEvent data, CancellationToken cancellationToken)
    {
        var apiKey = _configuration["Brevo:ApiKey"];
        var senderEmail = _configuration["Brevo:SenderEmail"];
        var recipientDomain = _configuration["Brevo:RecipientDomain"];

        if (string.IsNullOrWhiteSpace(apiKey) ||
            string.IsNullOrWhiteSpace(senderEmail) ||
            string.IsNullOrWhiteSpace(data._userId))
        {
            _logger.LogDebug("Email notification is not configured for order {OrderId}.", data._orderId);
            return;
        }

        var recipientEmail = data._userId.Contains('@')
            ? data._userId
            : string.IsNullOrWhiteSpace(recipientDomain)
                ? null
                : $"{data._userId}@{recipientDomain}";

        if (recipientEmail is null)
        {
            _logger.LogWarning(
                "Email notification recipient domain is not configured for order {OrderId}.",
                data._orderId);
            return;
        }

        try
        {
            recipientEmail = new MailAddress(recipientEmail).Address;
            senderEmail = new MailAddress(senderEmail).Address;
        }
        catch (FormatException)
        {
            _logger.LogWarning("Email notification address is invalid for order {OrderId}.", data._orderId);
            return;
        }

        var subject = $"FlashSale order {data._orderId}: {data._state}";
        var htmlContent = $"""
            <h2>Order status update</h2>
            <p>Order: {HtmlEncoder.Default.Encode(data._orderId.ToString())}</p>
            <p>Status: {HtmlEncoder.Default.Encode(data._state.ToString())}</p>
            <p>Product: {HtmlEncoder.Default.Encode(data._productId.ToString())}</p>
            <p>Quantity: {HtmlEncoder.Default.Encode(data._qty.ToString())}</p>
            <p>Total: {HtmlEncoder.Default.Encode(data._price.ToString("C"))}</p>
            """;

        using var request = new HttpRequestMessage(HttpMethod.Post, "smtp/email");
        request.Headers.Add("api-key", apiKey);
        request.Content = JsonContent.Create(new
        {
            sender = new
            {
                name = _configuration["Brevo:SenderName"] ?? "FlashSale",
                email = senderEmail
            },
            to = new[] { new { email = recipientEmail } },
            subject,
            htmlContent
        });

        using var response = await _httpClient.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            _logger.LogWarning(
                "Email notification failed for order {OrderId} with status {StatusCode}.",
                data._orderId,
                (int)response.StatusCode);
        }
    }
}