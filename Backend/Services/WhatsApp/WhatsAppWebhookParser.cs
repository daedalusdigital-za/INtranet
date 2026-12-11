using System.Text.Json;

namespace ProjectTracker.API.Services.WhatsApp
{
    public record WaInbound(string From, string? Name, string WaMessageId, string Type, string? Body, string? MediaId, string? MediaMime, string? FileName, DateTime AtSast);
    public record WaStatus(string WaMessageId, string Status, string? Recipient, string? Error, DateTime AtSast);
    public record WaWebhook(List<WaInbound> Messages, List<WaStatus> Statuses);

    /// <summary>Reads Meta's WhatsApp Cloud API webhook body (entry → changes → value → contacts/messages/statuses).</summary>
    public static class WhatsAppWebhookParser
    {
        private static readonly string[] MediaTypes = { "image", "document", "audio", "video", "sticker" };

        public static WaWebhook Parse(string json)
        {
            var result = new WaWebhook(new(), new());
            JsonDocument doc;
            try { doc = JsonDocument.Parse(json); } catch (JsonException) { return result; }
            using (doc)
            {
                if (!doc.RootElement.TryGetProperty("entry", out var entries) || entries.ValueKind != JsonValueKind.Array) return result;
                foreach (var entry in entries.EnumerateArray())
                {
                    if (!entry.TryGetProperty("changes", out var changes) || changes.ValueKind != JsonValueKind.Array) continue;
                    foreach (var change in changes.EnumerateArray())
                    {
                        if (!change.TryGetProperty("value", out var value)) continue;
                        var names = new Dictionary<string, string>();
                        if (value.TryGetProperty("contacts", out var contacts) && contacts.ValueKind == JsonValueKind.Array)
                            foreach (var c in contacts.EnumerateArray())
                                if (Str(c, "wa_id") is string id && c.TryGetProperty("profile", out var p) && Str(p, "name") is string n) names[id] = n;

                        if (value.TryGetProperty("messages", out var msgs) && msgs.ValueKind == JsonValueKind.Array)
                            foreach (var m in msgs.EnumerateArray())
                            {
                                var from = Str(m, "from"); var id = Str(m, "id");
                                if (from == null || id == null) continue;
                                var type = Str(m, "type") ?? "other";
                                string? body = null, mediaId = null, mime = null, file = null;
                                if (type == "text" && m.TryGetProperty("text", out var t)) body = Str(t, "body");
                                else if (MediaTypes.Contains(type) && m.TryGetProperty(type, out var media))
                                { mediaId = Str(media, "id"); mime = Str(media, "mime_type"); body = Str(media, "caption"); file = Str(media, "filename"); }
                                else if (type == "button" && m.TryGetProperty("button", out var b)) body = Str(b, "text");
                                else if (type == "interactive" && m.TryGetProperty("interactive", out var it))
                                    body = it.TryGetProperty("button_reply", out var br) ? Str(br, "title") : it.TryGetProperty("list_reply", out var lr) ? Str(lr, "title") : null;
                                else if (type == "location" && m.TryGetProperty("location", out var loc))
                                    body = $"📍 {Str(loc, "name") ?? ""} {Num(loc, "latitude")},{Num(loc, "longitude")}".Trim();
                                if (type == "sticker") type = "image";
                                result.Messages.Add(new WaInbound(from, names.GetValueOrDefault(from), id, MediaTypes.Contains(type) || type == "text" ? type : (body != null ? "text" : "other"),
                                    body, mediaId, mime, file, Time(m)));
                            }

                        if (value.TryGetProperty("statuses", out var sts) && sts.ValueKind == JsonValueKind.Array)
                            foreach (var s in sts.EnumerateArray())
                            {
                                var id = Str(s, "id"); var st = Str(s, "status");
                                if (id == null || st == null) continue;
                                string? err = null;
                                if (s.TryGetProperty("errors", out var errs) && errs.ValueKind == JsonValueKind.Array && errs.GetArrayLength() > 0)
                                    err = Str(errs[0], "title") ?? Str(errs[0], "message");
                                result.Statuses.Add(new WaStatus(id, st, Str(s, "recipient_id"), err, Time(s)));
                            }
                    }
                }
            }
            return result;
        }

        private static string? Str(JsonElement e, string name) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        private static string Num(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetRawText() : "";

        private static DateTime Time(JsonElement e) =>
            long.TryParse(Str(e, "timestamp"), out var ts) ? DateTimeOffset.FromUnixTimeSeconds(ts).UtcDateTime.AddHours(2) : DateTime.UtcNow.AddHours(2);
    }
}
