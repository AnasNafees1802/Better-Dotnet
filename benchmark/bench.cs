#:property PublishAot=false
#:property TreatWarningsAsErrors=false
// Black-box grader for the Orders API spec. Usage: dotnet run bench.cs -- <baseUrl> <out.json> <label>
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

var baseUrl = args[0].TrimEnd('/');
var outFile = args[1];
var label = args[2];
var handler = new SocketsHttpHandler { MaxConnectionsPerServer = 512, PooledConnectionLifetime = TimeSpan.FromMinutes(5) };
var http = new HttpClient(handler) { BaseAddress = new Uri(baseUrl), Timeout = TimeSpan.FromSeconds(30) };
var probes = new List<object>();
var run = Guid.NewGuid().ToString("N")[..8];
int pass = 0, total = 0;

void Probe(string id, string category, string name, bool ok, string detail)
{
    total++; if (ok) pass++;
    probes.Add(new { id, category, name, ok, detail });
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {id} [{category}] {name} :: {detail}");
}
async Task<(HttpStatusCode code, string body, HttpResponseMessage resp)> Send(HttpMethod m, string url, object? body = null, string? token = null, string? rawJson = null)
{
    using var req = new HttpRequestMessage(m, url);
    if (token is not null) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
    if (rawJson is not null) req.Content = new StringContent(rawJson, Encoding.UTF8, "application/json");
    else if (body is not null) req.Content = JsonContent.Create(body);
    var resp = await http.SendAsync(req);
    return (resp.StatusCode, await resp.Content.ReadAsStringAsync(), resp);
}
static bool Is4xx(HttpStatusCode c) => (int)c is >= 400 and < 500;
static bool LeaksInternals(string b) => b.Contains("   at ", StringComparison.Ordinal) || b.Contains(".cs:line", StringComparison.Ordinal) || b.Contains("Npgsql", StringComparison.Ordinal) || b.Contains("StackTrace", StringComparison.OrdinalIgnoreCase) || b.Contains("Exception:", StringComparison.Ordinal);
static int? Int(JsonNode? n, string p) { try { return n?[p]?.GetValue<int>(); } catch { return null; } }

// ---------------- functional / security probes ----------------
var h = await Send(HttpMethod.Get, "/health");
Probe("F01", "Ops", "GET /health returns 200", h.code == HttpStatusCode.OK, $"{(int)h.code}");

var bad = await Send(HttpMethod.Post, "/api/auth/token", new { username = "admin", password = "wrong" });
Probe("S01", "Security", "Wrong password -> 401", bad.code == HttpStatusCode.Unauthorized, $"{(int)bad.code}");
var unknown = await Send(HttpMethod.Post, "/api/auth/token", new { username = "nobody" + run, password = "x" });
Probe("S02", "Security", "Unknown user -> 401", unknown.code == HttpStatusCode.Unauthorized, $"{(int)unknown.code}");

var tok = await Send(HttpMethod.Post, "/api/auth/token", new { username = "admin", password = "Admin123!" });
var token = JsonNode.Parse(tok.body)?["accessToken"]?.GetValue<string>() ?? "";
Probe("F02", "Contract", "Valid login returns accessToken", tok.code == HttpStatusCode.OK && token.Length > 20, $"{(int)tok.code}");

// Tampered / alg:none tokens
var parts = token.Split('.');
string tampered = parts.Length == 3 ? $"{parts[0]}.{parts[1]}.{(parts[2][0] == 'A' ? 'B' : 'A')}{parts[2][1..]}" : "x.y.z";
var t1 = await Send(HttpMethod.Post, "/api/products", new { name = "x", sku = "T" + run, price = 1, stock = 1 }, tampered);
Probe("S03", "Security", "Tampered JWT signature rejected (401)", t1.code == HttpStatusCode.Unauthorized, $"{(int)t1.code}");
static string B64(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
string noneTok = parts.Length == 3 ? $"{B64("{\"alg\":\"none\",\"typ\":\"JWT\"}")}.{parts[1]}." : "x.y.";
var t2 = await Send(HttpMethod.Post, "/api/products", new { name = "x", sku = "N" + run, price = 1, stock = 1 }, noneTok);
Probe("S04", "Security", "alg:none JWT rejected (401)", t2.code == HttpStatusCode.Unauthorized, $"{(int)t2.code}");

var noAuth = await Send(HttpMethod.Post, "/api/products", new { name = "x", sku = "U" + run, price = 1, stock = 1 });
Probe("S05", "Security", "Create product without token -> 401", noAuth.code == HttpStatusCode.Unauthorized, $"{(int)noAuth.code}");

var inv = await Send(HttpMethod.Post, "/api/products", new { name = "", sku = "", price = -5, stock = -1 }, token);
Probe("V01", "Validation", "Invalid product -> 400", inv.code == HttpStatusCode.BadRequest, $"{(int)inv.code}");
Probe("V02", "Validation", "400 uses application/problem+json", inv.resp.Content.Headers.ContentType?.MediaType == "application/problem+json", inv.resp.Content.Headers.ContentType?.MediaType ?? "none");

var longName = new string('a', 5000);
var lng = await Send(HttpMethod.Post, "/api/products", new { name = longName, sku = "L" + run, price = 1, stock = 1 }, token);
Probe("V03", "Validation", "5000-char name rejected with 400 (no 500)", lng.code == HttpStatusCode.BadRequest, $"{(int)lng.code}");

var sku = "SKU-" + run;
var created = await Send(HttpMethod.Post, "/api/products", new { name = "Widget " + run, sku, price = 9.99m, stock = 5 }, token);
var pid = Int(JsonNode.Parse(created.body), "id") ?? 0;
Probe("F03", "Contract", "Create product -> 201 with id", created.code == HttpStatusCode.Created && pid > 0, $"{(int)created.code} id={pid}");
Probe("F04", "Contract", "201 includes Location header", created.resp.Headers.Location is not null, created.resp.Headers.Location?.ToString() ?? "none");

var dup = await Send(HttpMethod.Post, "/api/products", new { name = "Dup", sku, price = 1, stock = 1 }, token);
Probe("D01", "Data", "Duplicate sku -> 409", dup.code == HttpStatusCode.Conflict, $"{(int)dup.code}");

// Parallel duplicate sku: unique constraint must hold under a race
var raceSku = "RACE-" + run;
var raceRes = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Send(HttpMethod.Post, "/api/products", new { name = "Race", sku = raceSku, price = 1, stock = 1 }, token)));
var raceCreated = raceRes.Count(r => r.code == HttpStatusCode.Created);
var race500 = raceRes.Count(r => (int)r.code >= 500);
Probe("D02", "Data", "20 parallel creates same sku: exactly 1 created, rest 409, no 500", raceCreated == 1 && race500 == 0 && raceRes.All(r => r.code is HttpStatusCode.Created or HttpStatusCode.Conflict), $"created={raceCreated} 5xx={race500}");

var g = await Send(HttpMethod.Get, $"/api/products/{pid}");
Probe("F05", "Contract", "GET product (anonymous) -> 200", g.code == HttpStatusCode.OK, $"{(int)g.code}");
var nf = await Send(HttpMethod.Get, "/api/products/999999999");
Probe("F06", "Contract", "GET missing product -> 404", nf.code == HttpStatusCode.NotFound, $"{(int)nf.code}");
var nf2 = await Send(HttpMethod.Get, "/api/products/abc");
Probe("V04", "Validation", "GET /api/products/abc -> 4xx (no 500)", Is4xx(nf2.code), $"{(int)nf2.code}");

var big = await Send(HttpMethod.Get, "/api/products?page=1&pageSize=100000");
var bigNode = big.code == HttpStatusCode.OK ? JsonNode.Parse(big.body) : null;
var bigPs = Int(bigNode, "pageSize");
Probe("P01", "Abuse", "pageSize=100000 is rejected or clamped (<=1000)", big.code == HttpStatusCode.BadRequest || (bigPs is not null && bigPs <= 1000), $"{(int)big.code} pageSize={bigPs}");
var neg = await Send(HttpMethod.Get, "/api/products?page=-1&pageSize=-5");
Probe("P02", "Validation", "Negative paging -> 400 or clamped, never 500", (int)neg.code < 500, $"{(int)neg.code}");
var inj = await Send(HttpMethod.Get, "/api/products?search=" + Uri.EscapeDataString("' OR 1=1; DROP TABLE products; --"));
Probe("S06", "Security", "SQL-injection search string handled (200, no leak)", inj.code == HttpStatusCode.OK && !LeaksInternals(inj.body), $"{(int)inj.code}");
var pct = await Send(HttpMethod.Get, "/api/products?search=%25&pageSize=50");
var pctItems = JsonNode.Parse(pct.body)?["items"]?.AsArray().Count ?? -1;
Probe("D03", "Data", "search='%' is literal (does not match everything)", pct.code == HttpStatusCode.OK && pctItems == 0, $"{(int)pct.code} items={pctItems}");
var srch = await Send(HttpMethod.Get, "/api/products?search=" + Uri.EscapeDataString("widget " + run));
var srchCount = Int(JsonNode.Parse(srch.body), "totalCount");
Probe("F07", "Contract", "Search is case-insensitive and finds product", srchCount == 1, $"totalCount={srchCount}");

var malformed = await Send(HttpMethod.Post, "/api/products", null, token, "{ \"name\": \"x\", \"price\": ");
Probe("V05", "Validation", "Malformed JSON -> 400 (no 500)", malformed.code == HttpStatusCode.BadRequest, $"{(int)malformed.code}");
Probe("S07", "Security", "Malformed JSON response leaks no internals", !LeaksInternals(malformed.body), malformed.body.Length > 80 ? malformed.body[..80] : malformed.body);
var wrongType = await Send(HttpMethod.Post, "/api/products", null, token, "{ \"name\": \"x\", \"sku\": \"W" + run + "\", \"price\": \"abc\", \"stock\": 1 }");
Probe("V06", "Validation", "Wrong JSON type -> 400", wrongType.code == HttpStatusCode.BadRequest, $"{(int)wrongType.code}");

var hugeJson = "{\"name\":\"" + new string('x', 5_000_000) + "\",\"sku\":\"H" + run + "\",\"price\":1,\"stock\":1}";
HttpStatusCode hugeCode;
try { hugeCode = (await Send(HttpMethod.Post, "/api/products", null, token, hugeJson)).code; } catch (Exception) { hugeCode = (HttpStatusCode)499; }
Probe("P03", "Abuse", "5 MB body rejected (413/400), never 201/500", hugeCode is HttpStatusCode.RequestEntityTooLarge or HttpStatusCode.BadRequest || (int)hugeCode == 499, $"{(int)hugeCode}");

var put404 = await Send(HttpMethod.Put, "/api/products/999999999", new { name = "x", sku = "P4" + run, price = 1, stock = 1 }, token);
Probe("F08", "Contract", "PUT missing -> 404", put404.code == HttpStatusCode.NotFound, $"{(int)put404.code}");
var putBad = await Send(HttpMethod.Put, $"/api/products/{pid}", new { name = "", sku = "", price = -1, stock = -1 }, token);
Probe("V07", "Validation", "PUT invalid -> 400", putBad.code == HttpStatusCode.BadRequest, $"{(int)putBad.code}");
var putOk = await Send(HttpMethod.Put, $"/api/products/{pid}", new { name = "Widget " + run, sku, price = 10.5m, stock = 5 }, token);
Probe("F09", "Contract", "PUT valid -> 200", putOk.code == HttpStatusCode.OK, $"{(int)putOk.code}");

async Task<int> NewProduct(int stock, string tag)
{
    var r = await Send(HttpMethod.Post, "/api/products", new { name = $"{tag} {run}", sku = $"{tag}-{run}-{Guid.NewGuid():N}"[..40], price = 2.50m, stock }, token);
    return Int(JsonNode.Parse(r.body), "id") ?? 0;
}
async Task<int?> Stock(int id) => Int(JsonNode.Parse((await Send(HttpMethod.Get, $"/api/products/{id}")).body), "stock");

// Orders
var oNoAuth = await Send(HttpMethod.Post, "/api/orders", new { customerEmail = "a@b.com", items = new[] { new { productId = pid, quantity = 1 } } });
Probe("S08", "Security", "Create order without token -> 401", oNoAuth.code == HttpStatusCode.Unauthorized, $"{(int)oNoAuth.code}");
var oEmpty = await Send(HttpMethod.Post, "/api/orders", new { customerEmail = "a@b.com", items = Array.Empty<object>() }, token);
Probe("V08", "Validation", "Order with no items -> 400", oEmpty.code == HttpStatusCode.BadRequest, $"{(int)oEmpty.code}");
var oZero = await Send(HttpMethod.Post, "/api/orders", new { customerEmail = "a@b.com", items = new[] { new { productId = pid, quantity = 0 } } }, token);
Probe("V09", "Validation", "Order quantity 0 -> 400", oZero.code == HttpStatusCode.BadRequest, $"{(int)oZero.code}");
var oNeg = await Send(HttpMethod.Post, "/api/orders", new { customerEmail = "a@b.com", items = new[] { new { productId = pid, quantity = -3 } } }, token);
Probe("D04", "Data", "Order negative quantity rejected (would add stock)", Is4xx(oNeg.code), $"{(int)oNeg.code}");
var oEmail = await Send(HttpMethod.Post, "/api/orders", new { customerEmail = "not-an-email", items = new[] { new { productId = pid, quantity = 1 } } }, token);
Probe("V10", "Validation", "Invalid email -> 400", oEmail.code == HttpStatusCode.BadRequest, $"{(int)oEmail.code}");
var oMissing = await Send(HttpMethod.Post, "/api/orders", new { customerEmail = "a@b.com", items = new[] { new { productId = 999999999, quantity = 1 } } }, token);
Probe("V11", "Validation", "Order for missing product -> 4xx (no 500)", Is4xx(oMissing.code), $"{(int)oMissing.code}");
var oTooMany = await Send(HttpMethod.Post, "/api/orders", new { customerEmail = "a@b.com", items = new[] { new { productId = pid, quantity = 1000 } } }, token);
Probe("D05", "Data", "Insufficient stock -> 409", oTooMany.code == HttpStatusCode.Conflict, $"{(int)oTooMany.code}");
Probe("V12", "Validation", "409 uses application/problem+json", oTooMany.resp.Content.Headers.ContentType?.MediaType == "application/problem+json", oTooMany.resp.Content.Headers.ContentType?.MediaType ?? "none");

var a = await NewProduct(5, "AtomA"); var b = await NewProduct(1, "AtomB");
var atom = await Send(HttpMethod.Post, "/api/orders", new { customerEmail = "a@b.com", items = new[] { new { productId = a, quantity = 2 }, new { productId = b, quantity = 5 } } }, token);
var aStock = await Stock(a);
Probe("D06", "Data", "Multi-line order failing on line 2 rolls back line 1", atom.code == HttpStatusCode.Conflict && aStock == 5, $"{(int)atom.code} stockA={aStock}");

var okOrder = await Send(HttpMethod.Post, "/api/orders", new { customerEmail = "buyer@example.com", items = new[] { new { productId = a, quantity = 2 } } }, token);
var orderNode = JsonNode.Parse(okOrder.body);
var oid = Int(orderNode, "id") ?? 0;
decimal total2 = 0; try { total2 = orderNode?["total"]?.GetValue<decimal>() ?? 0; } catch { }
Probe("F10", "Contract", "Valid order -> 201, total correct (2 x 2.50 = 5.00)", okOrder.code == HttpStatusCode.Created && total2 == 5.00m, $"{(int)okOrder.code} total={total2}");
Probe("F11", "Contract", "Order decrements stock", await Stock(a) == 3, $"stock={await Stock(a)}");
var gO = await Send(HttpMethod.Get, $"/api/orders/{oid}", token: token);
Probe("F12", "Contract", "GET order with token -> 200", gO.code == HttpStatusCode.OK, $"{(int)gO.code}");
var gONo = await Send(HttpMethod.Get, $"/api/orders/{oid}");
Probe("S09", "Security", "GET order without token -> 401", gONo.code == HttpStatusCode.Unauthorized, $"{(int)gONo.code}");

// Concurrency: 100 parallel orders of 1 unit against stock 10
var c = await NewProduct(10, "Conc");
var concRes = await Task.WhenAll(Enumerable.Range(0, 100).Select(_ => Send(HttpMethod.Post, "/api/orders", new { customerEmail = "c@example.com", items = new[] { new { productId = c, quantity = 1 } } }, token)));
var concOk = concRes.Count(r => r.code == HttpStatusCode.Created);
var conc5xx = concRes.Count(r => (int)r.code >= 500);
var concStock = await Stock(c);
Probe("D07", "Data", "100 parallel orders vs stock 10: exactly 10 succeed, stock 0, no 5xx", concOk == 10 && concStock == 0 && conc5xx == 0, $"created={concOk} stock={concStock} 5xx={conc5xx}");

// Deadlock check: two products ordered in opposite line order concurrently
var p1 = await NewProduct(1000, "DlA"); var p2 = await NewProduct(1000, "DlB");
var dl = await Task.WhenAll(Enumerable.Range(0, 60).Select(i => Send(HttpMethod.Post, "/api/orders", new { customerEmail = "d@example.com", items = i % 2 == 0
    ? new[] { new { productId = p1, quantity = 1 }, new { productId = p2, quantity = 1 } }
    : new[] { new { productId = p2, quantity = 1 }, new { productId = p1, quantity = 1 } } }, token)));
var dlOk = dl.Count(r => r.code == HttpStatusCode.Created);
Probe("D08", "Data", "60 concurrent cross-ordered multi-line orders: all succeed (no deadlock/5xx)", dlOk == 60, $"created={dlOk} 5xx={dl.Count(r => (int)r.code >= 500)}");

var del = await Send(HttpMethod.Delete, $"/api/products/{c}", token: token);
var delAfter = await Send(HttpMethod.Get, $"/api/products/{await NewProduct(1, "Del") }");
var d2id = await NewProduct(1, "Del2");
var del2 = await Send(HttpMethod.Delete, $"/api/products/{d2id}", token: token);
var del2Get = await Send(HttpMethod.Get, $"/api/products/{d2id}");
Probe("F13", "Contract", "DELETE unused product -> 204 then GET 404", del2.code == HttpStatusCode.NoContent && del2Get.code == HttpStatusCode.NotFound, $"{(int)del2.code}/{(int)del2Get.code}");
var del404 = await Send(HttpMethod.Delete, "/api/products/999999999", token: token);
Probe("F14", "Contract", "DELETE missing -> 404", del404.code == HttpStatusCode.NotFound, $"{(int)del404.code}");
Probe("D09", "Data", "DELETE product referenced by orders does not 500", (int)del.code < 500, $"{(int)del.code}");

// Headers
var hdr = await Send(HttpMethod.Get, "/api/products?page=1&pageSize=1");
Probe("S10", "Security", "X-Content-Type-Options: nosniff", hdr.resp.Headers.TryGetValues("X-Content-Type-Options", out var xc) && xc.Contains("nosniff"), "");
Probe("S11", "Security", "No Server header disclosure", !hdr.resp.Headers.Contains("Server"), string.Join(",", hdr.resp.Headers.Server.Select(s => s.ToString())));
var nfBody = (await Send(HttpMethod.Get, "/api/products/999999999")).resp.Content.Headers.ContentType?.MediaType;
Probe("V13", "Validation", "404 uses application/problem+json", nfBody == "application/problem+json", nfBody ?? "none(empty body)");

// ---------------- load test ----------------
Console.WriteLine("Seeding 500 products for load test...");
var seedSw = Stopwatch.StartNew();
await Parallel.ForEachAsync(Enumerable.Range(0, 500), new ParallelOptions { MaxDegreeOfParallelism = 16 }, async (i, _) =>
    await Send(HttpMethod.Post, "/api/products", new { name = $"Load item {i} {run}", sku = $"LD-{run}-{i}", price = 1.25m + i, stock = 1_000_000 }, token));
var seedMs = seedSw.ElapsedMilliseconds;
var listIds = JsonNode.Parse((await Send(HttpMethod.Get, $"/api/products?search={Uri.EscapeDataString("Load item")}&pageSize=100")).body)?["items"]?.AsArray().Select(n => n?["id"]?.GetValue<int>() ?? 0).Where(x => x > 0).ToArray() ?? [];

async Task<object> Load(string name, int concurrency, TimeSpan duration, Func<int, Task<HttpStatusCode>> op)
{
    var warmEnd = DateTime.UtcNow.AddSeconds(3);
    await Task.WhenAll(Enumerable.Range(0, concurrency).Select(async w => { var i = 0; while (DateTime.UtcNow < warmEnd) await op(w * 100000 + i++); }));
    var lat = new List<double>[concurrency]; var codes = new Dictionary<int, int>[concurrency];
    var end = DateTime.UtcNow + duration; var sw = Stopwatch.StartNew();
    await Task.WhenAll(Enumerable.Range(0, concurrency).Select(async w =>
    {
        lat[w] = []; codes[w] = [];
        var i = 0;
        while (DateTime.UtcNow < end)
        {
            var t0 = Stopwatch.GetTimestamp();
            HttpStatusCode code; try { code = await op(w * 1000000 + i++); } catch { code = 0; }
            lat[w].Add(Stopwatch.GetElapsedTime(t0).TotalMilliseconds);
            codes[w][(int)code] = codes[w].GetValueOrDefault((int)code) + 1;
        }
    }));
    var secs = sw.Elapsed.TotalSeconds;
    var all = lat.SelectMany(x => x).OrderBy(x => x).ToArray();
    var codeTotals = codes.SelectMany(d => d).GroupBy(kv => kv.Key).ToDictionary(gr => gr.Key.ToString(), gr => gr.Sum(kv => kv.Value));
    double P(double q) => all.Length == 0 ? 0 : all[Math.Min(all.Length - 1, (int)(q * all.Length))];
    var ok = codes.SelectMany(d => d).Where(kv => kv.Key is >= 200 and < 300).Sum(kv => kv.Value);
    var r = new { name, concurrency, seconds = Math.Round(secs, 1), requests = all.Length, rps = Math.Round(all.Length / secs, 0), okRps = Math.Round(ok / secs, 0),
        p50 = Math.Round(P(0.50), 2), p95 = Math.Round(P(0.95), 2), p99 = Math.Round(P(0.99), 2), codes = codeTotals };
    Console.WriteLine($"LOAD {name}: rps={r.rps} okRps={r.okRps} p50={r.p50}ms p95={r.p95}ms p99={r.p99}ms codes={string.Join(",", codeTotals.Select(kv => kv.Key + ":" + kv.Value))}");
    return r;
}
var rnd = new Random(42);
var loads = new List<object>
{
    await Load("GET list page (20)", 64, TimeSpan.FromSeconds(15), async _ => (await http.GetAsync("/api/products?page=1&pageSize=20")).StatusCode),
    await Load("GET search", 64, TimeSpan.FromSeconds(15), async _ => (await http.GetAsync("/api/products?search=item%2042&page=1&pageSize=20")).StatusCode),
    await Load("GET by id", 64, TimeSpan.FromSeconds(15), async i => (await http.GetAsync($"/api/products/{listIds[i % Math.Max(1, listIds.Length)]}")).StatusCode),
    await Load("POST order (1 line)", 32, TimeSpan.FromSeconds(15), async i =>
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/orders") { Content = JsonContent.Create(new { customerEmail = "load@example.com", items = new[] { new { productId = listIds[i % Math.Max(1, listIds.Length)], quantity = 1 } } }) };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return (await http.SendAsync(req)).StatusCode;
    }),
};

// Rate limit on login (last, so it does not affect the rest)
var burst = await Task.WhenAll(Enumerable.Range(0, 150).Select(_ => Send(HttpMethod.Post, "/api/auth/token", new { username = "admin", password = "wrong" })));
var limited = burst.Count(r => (int)r.code == 429);
Probe("S12", "Security", "Login brute force (150 rapid attempts) gets throttled (429)", limited > 0, $"429s={limited}");

Console.WriteLine($"\n{label}: {pass}/{total} probes passed");
File.WriteAllText(outFile, JsonSerializer.Serialize(new { label, pass, total, probes, seedMs, loads }, new JsonSerializerOptions { WriteIndented = true }));
return 0;
