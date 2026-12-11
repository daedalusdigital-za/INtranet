using ProjectTracker.API.Services.WhatsApp;
using Xunit;

namespace CallCentre.Tests;

public class WhatsAppWebhookParserTests
{
    private const string TextMsg = """
    {"object":"whatsapp_business_account","entry":[{"id":"WABA","changes":[{"field":"messages","value":{
      "messaging_product":"whatsapp","metadata":{"display_phone_number":"27110000000","phone_number_id":"123"},
      "contacts":[{"profile":{"name":"Dr Moyo"},"wa_id":"27821234567"}],
      "messages":[{"from":"27821234567","id":"wamid.A1","timestamp":"1765440000","type":"text","text":{"body":"Do you have gloves?"}}]}}]}]}
    """;

    private const string ImageMsg = """
    {"entry":[{"changes":[{"value":{"contacts":[{"profile":{"name":"Thabo"},"wa_id":"27731112222"}],
      "messages":[{"from":"27731112222","id":"wamid.B2","timestamp":"1765440100","type":"image","image":{"id":"MEDIA9","mime_type":"image/jpeg","caption":"this one"}}]}}]}]}
    """;

    private const string StatusMsg = """
    {"entry":[{"changes":[{"value":{"statuses":[{"id":"wamid.OUT1","status":"failed","timestamp":"1765440200","recipient_id":"27821234567",
      "errors":[{"code":131047,"title":"Re-engagement message"}]}]}}]}]}
    """;

    [Fact]
    public void Parses_text_message_with_contact_name()
    {
        var r = WhatsAppWebhookParser.Parse(TextMsg);
        var m = Assert.Single(r.Messages);
        Assert.Equal("27821234567", m.From);
        Assert.Equal("Dr Moyo", m.Name);
        Assert.Equal("wamid.A1", m.WaMessageId);
        Assert.Equal("text", m.Type);
        Assert.Equal("Do you have gloves?", m.Body);
        Assert.Equal(new DateTime(2025, 12, 11, 10, 0, 0), m.AtSast); // 1765440000 = 2025-12-11 08:00 UTC = 10:00 SAST
    }

    [Fact]
    public void Parses_image_with_media_id_and_caption()
    {
        var m = Assert.Single(WhatsAppWebhookParser.Parse(ImageMsg).Messages);
        Assert.Equal("image", m.Type);
        Assert.Equal("MEDIA9", m.MediaId);
        Assert.Equal("image/jpeg", m.MediaMime);
        Assert.Equal("this one", m.Body);
    }

    [Fact]
    public void Parses_failed_status_with_error()
    {
        var s = Assert.Single(WhatsAppWebhookParser.Parse(StatusMsg).Statuses);
        Assert.Equal("wamid.OUT1", s.WaMessageId);
        Assert.Equal("failed", s.Status);
        Assert.Equal("Re-engagement message", s.Error);
    }

    [Fact]
    public void Garbage_gives_empty_result() => Assert.Empty(WhatsAppWebhookParser.Parse("{\"hello\":1}").Messages);
}
