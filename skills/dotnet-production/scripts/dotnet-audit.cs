#:package Microsoft.CodeAnalysis.CSharp@5.12.0
#:property PublishAot=false
#:property TreatWarningsAsErrors=false
#:property NoWarn=IL2026;IL3050
// dotnet-audit: static production-readiness scan for .NET repositories.
// Usage:  dotnet run dotnet-audit.cs -- <repoPath> [--md report.md] [--json report.json] [--fail-on critical|high|medium|none]
// Requires .NET 10+ SDK (file-based apps). Read-only. Uses Roslyn syntax trees so comments, string contents,
// method async-ness and `if (env.IsDevelopment())` guards are understood. It is still a lead generator:
// verify every finding by reading the code. Suppress a reviewed finding with a trailing comment
// `// audit-ignore RULEID reason` on the line (or the line above), or a `.dotnet-audit-ignore` file at the repo
// root with lines `RULEID` or `RULEID path/prefix`.
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

var argList = args.ToList();
if (argList.Count == 0 || argList[0] is "-h" or "--help")
{
    Console.WriteLine("usage: dotnet run dotnet-audit.cs -- <repoPath> [--md out.md] [--json out.json] [--fail-on critical|high|medium|none]");
    return 0;
}
var root = Path.GetFullPath(argList[0]);
if (!Directory.Exists(root)) { Console.Error.WriteLine($"Not a directory: {root}"); return 1; }
string? Opt(string name) { var i = argList.IndexOf(name); return i >= 0 && i + 1 < argList.Count ? argList[i + 1] : null; }
var mdOut = Opt("--md");
var jsonOut = Opt("--json");
var failOn = (Opt("--fail-on") ?? "high").ToLowerInvariant();

var findings = new List<Finding>();
string[] skipDirs = ["bin", "obj", "node_modules", "TestResults", "packages", "wwwroot", "artifacts"];

IEnumerable<string> Files(params string[] patterns) =>
    patterns.SelectMany(p => Directory.EnumerateFiles(root, p, SearchOption.AllDirectories))
        .Where(f => !Path.GetRelativePath(root, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).SkipLast(1)
            .Any(seg => skipDirs.Contains(seg, StringComparer.OrdinalIgnoreCase) || (seg.Length > 1 && seg[0] == '.' && !seg.Equals(".github", StringComparison.OrdinalIgnoreCase))))
        .Distinct();

string Rel(string f) => Path.GetRelativePath(root, f).Replace('\\', '/');
static bool IsTestPath(string rel) => Regex.IsMatch(rel, @"(^|/)(tests?|[^/]*\.Tests?|[^/]*Tests?)(/|$)", RegexOptions.IgnoreCase);
static bool IsGenerated(string rel) => rel.Contains("/Migrations/", StringComparison.OrdinalIgnoreCase) || rel.EndsWith(".Designer.cs", StringComparison.OrdinalIgnoreCase) || rel.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase);

// Repo-level suppressions
var ignoreFile = Path.Combine(root, ".dotnet-audit-ignore");
var ignores = File.Exists(ignoreFile)
    ? File.ReadAllLines(ignoreFile).Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#'))
        .Select(l => { var p = l.Split(' ', 2, StringSplitOptions.TrimEntries); return (Rule: p[0], Prefix: p.Length > 1 ? p[1] : ""); }).ToList()
    : [];
var suppressedCount = 0;
void Add(Finding f)
{
    if (ignores.Any(i => i.Rule.Equals(f.Rule, StringComparison.OrdinalIgnoreCase) && f.File.StartsWith(i.Prefix, StringComparison.OrdinalIgnoreCase))) { suppressedCount++; return; }
    findings.Add(f);
}

const RegexOptions RX = RegexOptions.Compiled | RegexOptions.CultureInvariant;
const RegexOptions RXI = RX | RegexOptions.IgnoreCase;

// ---------- C# rules ----------
// Ctx flags: InString = match may start inside a string literal; DevGuardOk = skip when inside if(IsDevelopment / "Development");
// AsyncOnly = only inside async methods/lambdas; Secret = redact snippet.
var rules = new List<Rule>
{
    // Security
    new("SEC001", Sev.Critical, "Security", @"\b(FromSqlRaw|ExecuteSqlRaw(Async)?|SqlQueryRaw)\s*(<[^>]+>)?\s*\(\s*(\$@?""|@?\$""|[^,)]*\+\s*[A-Za-z_])", RX,
        "Raw SQL built with interpolation or concatenation (SQL injection).", "Use FromSql($\"...\") / ExecuteSql($\"...\") / SqlQuery($\"...\"), which parameterize interpolated values."),
    new("SEC002", Sev.Critical, "Security", @"SetIsOriginAllowed\s*\(\s*(_|\w+)\s*=>\s*true\s*\)", RX,
        "CORS allows every origin via SetIsOriginAllowed(_ => true).", "Use WithOrigins(configured list). Combined with AllowCredentials this lets any site act as the user."),
    new("SEC003", Sev.High, "Security", @"\bValidate(Issuer|Audience|Lifetime|IssuerSigningKey)\s*=\s*false", RX,
        "JWT validation check disabled.", "Set ValidateIssuer/ValidateAudience/ValidateLifetime/ValidateIssuerSigningKey = true with real values.", DevGuardOk: true),
    new("SEC004", Sev.Medium, "Security", @"RequireHttpsMetadata\s*=\s*false", RX,
        "JWT/OIDC metadata over plain HTTP allowed (signing keys can be swapped in transit).", "RequireHttpsMetadata = !env.IsDevelopment().", DevGuardOk: true),
    new("SEC005", Sev.High, "Security", @"\b(MD5|SHA1)\s*\.\s*(Create|HashData)\b|new\s+(MD5|SHA1)(CryptoServiceProvider|Managed)\b", RX,
        "Broken hash algorithm (MD5/SHA1).", "SHA-256+ for integrity; PasswordHasher<T>/Argon2id for passwords; HMAC for signatures. Ignore if used only for non-security checksums (e.g. cache keys, ETags)."),
    new("SEC006", Sev.High, "Security", @"(SHA256|SHA512)\s*\.\s*(Create|HashData).*(?i:pass(word)?)|(?i:pass(word)?).*(SHA256|SHA512)\s*\.\s*(Create|HashData)", RX,
        "Password hashed with a fast hash (SHA-2).", "PasswordHasher<T> (PBKDF2) or Argon2id with per-user salt."),
    new("SEC007", Sev.Medium, "Security", @"new\s+Random\s*\(|Random\.Shared\.", RX,
        "System.Random near security-sensitive names; it is predictable.", "RandomNumberGenerator for tokens, OTPs, salts, ids, nonces.",
        LineFilter: l => Regex.IsMatch(l, "(?i)token|otp|secret|salt|password|nonce|apikey|verification|reset")),
    new("SEC008", Sev.Critical, "Security", @"\bBinaryFormatter\b|TypeNameHandling\s*=\s*TypeNameHandling\.(All|Auto|Objects|Arrays)", RX,
        "Unsafe deserialization (BinaryFormatter or Newtonsoft TypeNameHandling).", "System.Text.Json with known types; never deserialize type names from input."),
    new("SEC009", Sev.Medium, "Security", @"(Problem|BadRequest|StatusCode|Ok|Json|Content|NotFound|Conflict|UnprocessableEntity|Unauthorized)\s*\(.*\b(ex|e|exception|err)\s*\.\s*(Message|StackTrace|ToString\s*\(\s*\))", RX,
        "Exception message/stack returned to the client (information disclosure).", "Log the exception; return a generic ProblemDetails with a trace id. Safe only for exception types you own whose messages are written for users."),
    new("SEC010", Sev.High, "Security", @"(?i)\b(password|passwd|pwd|secret|apikey|api_key|signingkey|clientsecret|accesskey|privatekey)\w*\s*(=|:)\s*@?""[^""\s{]{8,}""", RX,
        "Hardcoded secret-like literal in code.", "Move to user-secrets (dev) and a secret store / env var (prod); rotate if it was ever real.",
        SkipTests: true, Secret: true,
        LineFilter: l => !Regex.IsMatch(l, @"(?i)(placeholder|example|changeme|your[-_]|\bnameof\b|ErrorMessage|Display\(|Description)")
                      && !Regex.IsMatch(l, @"(?i)(password|secret|apikey|api_key|key|token)\w*(Header|Name|Section|Path|Url|Claim|Type|Prefix|Scheme|Field|Param|Policy|Route|Label|Hint|Pattern)\b")),
    new("SEC011", Sev.Medium, "Security", @"DtdProcessing\s*=\s*DtdProcessing\.Parse|XmlResolver\s*=\s*new\s+XmlUrlResolver", RX,
        "XML parser allows DTD/external entities (XXE).", "DtdProcessing.Prohibit and XmlResolver = null."),
    new("SEC012", Sev.High, "Security", @"ServerCertificateCustomValidationCallback\s*=.*=>\s*true|DangerousAcceptAnyServerCertificateValidator", RX,
        "TLS certificate validation disabled.", "Remove; trust the right CA instead.", DevGuardOk: true),
    new("SEC013", Sev.Medium, "Security", @"Log(Information|Warning|Error|Debug|Critical|Trace)?\s*\(.*\{(Password|Token|AccessToken|RefreshToken|IdToken|Secret|ClientSecret|ApiKey|Jwt|Otp|CardNumber|Cvv|Iban)\}", RXI,
        "Sensitive value written to logs.", "Do not log secrets/tokens/PII (even truncated); log identifiers or redact (Microsoft.Extensions.Compliance.Redaction).", InString: true),
    new("SEC014", Sev.Medium, "Security", @"UseDeveloperExceptionPage\s*\(", RX,
        "Developer exception page enabled outside a Development guard.", "Only when env.IsDevelopment() (WebApplication already does this by default).", DevGuardOk: true),

    // Async / reliability
    new("ASY001", Sev.High, "Reliability", @"\.GetAwaiter\s*\(\s*\)\s*\.GetResult\s*\(\s*\)|Async\s*\([^;]*\)\s*\.Result\b|\.Wait\s*\(\s*\)\s*;", RX,
        "Sync-over-async blocks a thread (thread pool starvation, deadlocks).", "await the task; make the caller async.", SkipTests: true),
    new("ASY002", Sev.High, "Reliability", @"\basync\s+void\s+\w+\s*\((?![^)]*EventArgs)", RX,
        "async void method: exceptions crash the process and cannot be awaited.", "Return Task."),
    new("ASY003", Sev.Medium, "Reliability", @"new\s+HttpClient\s*\(", RX,
        "HttpClient created directly (socket exhaustion, stale DNS, no resilience).", "IHttpClientFactory / typed clients with AddStandardResilienceHandler().", SkipTests: true),
    new("ASY004", Sev.Low, "Reliability", @"\bThread\.Sleep\s*\(", RX,
        "Thread.Sleep blocks a thread.", "await Task.Delay(..., ct) or PeriodicTimer.", SkipTests: true),
    new("ASY005", Sev.Medium, "Reliability", @"\.SaveChanges\s*\(\s*\)", RX,
        "Synchronous SaveChanges in async server code.", "await SaveChangesAsync(ct).", SkipTests: true, AsyncOnly: true),
    new("ASY006", Sev.Medium, "Reliability", @"\.ForEach\s*\(\s*async\b", RX,
        "async lambda in List.ForEach is async void (fire and forget).", "foreach with await, or Parallel.ForEachAsync."),
    new("ASY007", Sev.Medium, "Reliability", @"catch\s*(\(\s*[\w.]*Exception\s*\w*\s*\))?\s*\{\s*\}", RX,
        "Empty catch swallows errors.", "Handle, log, or let it propagate."),
    new("ASY008", Sev.Low, "Reliability", @"\bthrow\s+(ex|e|exception)\s*;", RX,
        "throw ex; resets the stack trace.", "throw;"),

    // Data
    new("DAT001", Sev.Medium, "Data", @"\bDateTime\.Now\b", RX,
        "Local time in server code (DST bugs, ambiguous storage).", "DateTimeOffset.UtcNow or TimeProvider.GetUtcNow().", SkipTests: true),
    new("DAT002", Sev.Medium, "Data", @"\b(float|double)\??\s+\w*(Price|Amount|Balance|Total|Cost|Fee|Salary|Money|Payment|Charge|Tax|Revenue|Cash|Debit|Credit)\w*\b", RXI,
        "Floating point used for money (rounding errors).", "decimal with explicit precision. Converting to double only for Math.Pow/ratios and back is acceptable if documented; simulation/valuation models may use double by design, but stored or reported amounts must be decimal.", SkipTests: true,
        LineFilter: l => !Regex.IsMatch(l, @"(?i)\b(float|double)\??\s+\w*(Rate|Pct|Percent|Percentage|Ratio|Tolerance|Factor|Margin|Growth|Multiple|Weight|Score|Yield|Beta|Volatility)\b")),
    new("DAT003", Sev.Medium, "Data", @"\.Database\.Migrate(Async)?\s*\(", RX,
        "Migrations applied at application startup outside Development.", "Run migration bundles / idempotent scripts once in the pipeline; startup migration races across replicas and couples deploys to schema changes.", SkipTests: true, DevGuardOk: true),
    new("DAT004", Sev.Low, "Data", @"UseLazyLoadingProxies\s*\(", RX,
        "Lazy loading enabled (hidden N+1 queries).", "Explicit projection or Include."),
    new("DAT005", Sev.Medium, "Data", @"EnableSensitiveDataLogging\s*\(", RX,
        "EF sensitive data logging enabled outside a Development guard.", "Only in Development; it logs parameter values (PII, secrets).", DevGuardOk: true),
    new("DAT006", Sev.Low, "Performance", @"\.Count\s*\(\s*\)\s*(>\s*0|!=\s*0|>=\s*1)", RX,
        "Count() > 0 counts everything.", "Any() / AnyAsync()."),
    new("DAT007", Sev.Medium, "Performance", @"\.(ToList|ToArray)\s*\(\s*\)\s*\.\s*(Where|Count|Any|First|FirstOrDefault|Single|OrderBy|Skip|Take|Sum)\b", RX,
        "Materializes then filters in memory.", "Keep IQueryable and filter in SQL before ToListAsync (ignore if the source is already in memory).", SkipTests: true),
    new("DAT008", Sev.Medium, "Testing", @"UseInMemoryDatabase\s*\(", RX,
        "EF InMemory provider (ignores constraints, transactions, SQL semantics).", "Test against the real engine (Testcontainers or a disposable database).", OncePerFile: true),
    new("DAT009", Sev.Medium, "Data", @"\.(ToList|ToArray|First|FirstOrDefault|Single|SingleOrDefault|Any|Count|Sum|Max|Min)\s*\(", RX,
        "Synchronous EF query inside an async method.", "Use the Async variant with a CancellationToken.",
        SkipTests: true, AsyncOnly: true, StatementScope: true,
        LineFilter: l => Regex.IsMatch(l, @"^\s*(var\s+\w+\s*=|return\b|[\w.\[\]]+\s*=(?!=)|if\s*\(\s*!?)\s*(await\s+)?(_|this\.)?(db|context|dbContext|dbcontext|Context|DbContext)\s*\.\s*\w+\s*\.", RegexOptions.IgnoreCase) && !l.Contains("Async", StringComparison.Ordinal)),

    // Logging / perf
    new("LOG001", Sev.Low, "Performance", @"\.Log(Information|Warning|Error|Debug|Critical|Trace)\s*\(\s*(\w+\s*,\s*)?\$""", RX,
        "String interpolation in log call (loses structure, allocates even when disabled).", "Message template: LogInformation(\"Order {OrderId}\", id)."),
    new("PERF001", Sev.Low, "Performance", @"\bTask\.Run\s*\(", RX,
        "Task.Run on a server request path rarely helps and consumes pool threads; fire-and-forget loses errors and scoped services.", "Await I/O directly; use a hosted background queue for real background work.",
        SkipTests: true, FileFilter: rel => Regex.IsMatch(rel, "(?i)controller|endpoint|handler|service")),
};

var csFiles = Files("*.cs").ToList();
var allCode = new StringBuilder();
long codeLines = 0;
foreach (var file in csFiles)
{
    var rel = Rel(file);
    if (IsGenerated(rel)) continue;
    var isTest = IsTestPath(rel);
    var text = File.ReadAllText(file);
    allCode.AppendLine(text);
    var tree = CSharpSyntaxTree.ParseText(text);
    var syntaxRoot = tree.GetRoot();
    var srcLines = tree.GetText().Lines;
    if (!isTest) codeLines += srcLines.Count;
    var firedOnce = new HashSet<string>();

    for (var i = 0; i < srcLines.Count; i++)
    {
        var lineSpan = srcLines[i];
        var line = lineSpan.ToString();
        if (line.Length == 0) continue;
        foreach (var r in rules)
        {
            if (r.SkipTests && isTest) continue;
            if (r.OncePerFile && firedOnce.Contains(r.Id)) continue;
            if (r.FileFilter is not null && !r.FileFilter(rel)) continue;
            var m = r.Regex.Match(line);
            if (!m.Success) continue;
            var pos = lineSpan.Start + m.Index;
            if (InComment(syntaxRoot, pos)) continue;
            var token = syntaxRoot.FindToken(pos);
            // StatementScope rules test their filter against the whole enclosing statement, not the physical line.
            var filterText = r.StatementScope ? (token.Parent?.FirstAncestorOrSelf<StatementSyntax>()?.ToString() ?? line) : line;
            if (r.LineFilter is not null && !r.LineFilter(filterText.Trim())) continue;
            if (!r.InString && IsInsideString(token)) continue;
            if (r.AsyncOnly && !InAsyncCode(token)) continue;
            if (r.DevGuardOk && IsDevGuarded(token)) continue;
            if (Suppressed(srcLines, i, r.Id)) { suppressedCount++; continue; }
            var snippet = r.Secret ? RedactSecret(line.Trim()) : Trunc(line.Trim());
            Add(new(r.Id, r.Severity, r.Category, rel, i + 1, r.Message, r.Fix, snippet));
            firedOnce.Add(r.Id);
        }
    }

    // Multi-line empty catch blocks (syntax-accurate)
    foreach (var c in syntaxRoot.DescendantNodes().OfType<CatchClauseSyntax>())
        if (c.Block.Statements.Count == 0 && !c.Block.DescendantTrivia().Any(t => t.IsKind(SyntaxKind.SingleLineCommentTrivia) || t.IsKind(SyntaxKind.MultiLineCommentTrivia)))
        {
            var ln = c.GetLocation().GetLineSpan().StartLinePosition.Line;
            if (!findings.Any(f => f.Rule == "ASY007" && f.File == rel && f.Line == ln + 1) && !Suppressed(srcLines, ln, "ASY007"))
                Add(new("ASY007", Sev.Medium, "Reliability", rel, ln + 1, "Empty catch swallows errors (no comment explaining why).", "Handle, log, or let it propagate; if intentional, say why in a comment.", Trunc(srcLines[ln].ToString().Trim())));
        }

    // CORS: AllowCredentials in the same policy statement as any-origin
    foreach (var inv in syntaxRoot.DescendantNodes().OfType<InvocationExpressionSyntax>().Where(n => n.Expression is MemberAccessExpressionSyntax ma && ma.Name.Identifier.Text == "AllowCredentials"))
    {
        SyntaxNode scope = (SyntaxNode?)inv.FirstAncestorOrSelf<StatementSyntax>() ?? inv;
        if (scope.Parent is BlockSyntax blk && blk.Parent is LambdaExpressionSyntax) scope = blk;
        var s = scope.ToString();
        if (s.Contains("AllowAnyOrigin(", StringComparison.Ordinal) || Regex.IsMatch(s, @"SetIsOriginAllowed\s*\(\s*\w+\s*=>\s*true"))
        {
            var ln = inv.GetLocation().GetLineSpan().StartLinePosition.Line;
            if (!Suppressed(srcLines, ln, "SEC015"))
                Add(new("SEC015", Sev.Critical, "Security", rel, ln + 1, "CORS policy allows any origin together with credentials.", "Explicit origins when credentials are allowed.", Trunc(srcLines[ln].ToString().Trim())));
        }
    }
}
var code = allCode.ToString();

// ---------- project files ----------
var projFiles = Files("*.csproj").ToList();
var hasCpm = Files("Directory.Packages.props").Any();
string[] eol = ["net5.0", "net6.0", "net7.0", "net8.0", "net9.0"];
var commercial = new Dictionary<string, (int From, string Note)>(StringComparer.OrdinalIgnoreCase)
{
    ["MediatR"] = (13, "dual license from v13 (paid above a revenue threshold; check current terms)"),
    ["AutoMapper"] = (15, "dual license from v15 (paid above a revenue threshold; check current terms)"),
    ["MassTransit"] = (9, "commercial license from v9"),
    ["FluentAssertions"] = (8, "Xceed commercial license from v8 for commercial use"),
};
var packageVersions = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
var testProjects = new List<string>();

// MSBuild files parsed as XML. Simple $(Property) references are resolved from Directory.Build.props + the project;
// anything unresolved is reported as unknown instead of guessed.
static XDocument? LoadXml(string path) { try { return XDocument.Load(path); } catch (Exception) { return null; } }
// MSBuild semantics: a project imports only the NEAREST Directory.Build.props / .targets / Directory.Packages.props
// walking up from its folder; a parent file is included only when the nearer one imports it explicitly
// (GetPathOfFileAbove / an <Import> of a parent path).
List<string> ImportChain(string projectDir, string fileName)
{
    var chain = new List<string>();
    for (var dir = new DirectoryInfo(projectDir); dir is not null && dir.FullName.Length >= root.Length; dir = dir.Parent)
    {
        var candidate = Path.Combine(dir.FullName, fileName);
        if (!File.Exists(candidate)) continue;
        chain.Insert(0, candidate);                       // outermost first, so inner values win
        var text = File.ReadAllText(candidate);
        if (!Regex.IsMatch(text, $@"GetPathOfFileAbove\(\s*'?{Regex.Escape(fileName)}|<Import[^>]+\.\.[\\/][^>]*{Regex.Escape(fileName)}", RegexOptions.IgnoreCase)) break;
    }
    return chain;
}

foreach (var pf in projFiles)
{
    var rel = Rel(pf);
    var x = File.ReadAllText(pf);
    var doc = LoadXml(pf);
    if (doc is null) { Add(new("PRJ000", Sev.Low, "Maintainability", rel, 0, "Project file is not valid XML; project checks skipped.", "Fix the project file.", "")); continue; }
    var isTestProj = IsTestPath(rel) || Regex.IsMatch(x, @"Microsoft\.NET\.Test\.Sdk|xunit|NUnit|MSTest|TUnit", RegexOptions.IgnoreCase);
    if (isTestProj) testProjects.Add(pf);
    var projDir = Path.GetDirectoryName(pf)!;
    // Evaluation order matches MSBuild: Directory.Build.props -> project -> Directory.Build.targets (later wins).
    List<XDocument> Docs(string name) => ImportChain(projDir, name).Select(LoadXml).Where(d => d is not null).Cast<XDocument>().ToList();
    var propsDocs = Docs("Directory.Build.props");
    var targetsDocs = Docs("Directory.Build.targets");
    var centralVersions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    foreach (var d in ImportChain(projDir, "Directory.Packages.props").Select(LoadXml).Where(d => d is not null))
        foreach (var pv in d!.Descendants().Where(e => e.Name.LocalName == "PackageVersion"))
            if ((string?)pv.Attribute("Include") is { } pid) centralVersions[pid] = (string?)pv.Attribute("Version") ?? pv.Elements().FirstOrDefault(e => e.Name.LocalName == "Version")?.Value ?? "";

    var props = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    foreach (var src in propsDocs.Append(doc).Concat(targetsDocs))
        foreach (var p in src.Descendants().Where(e => e.Name.LocalName == "PropertyGroup").SelectMany(g => g.Elements()))
            props[p.Name.LocalName] = p.Value.Trim();
    string Resolve(string v) { for (var k = 0; k < 5 && v.Contains("$("); k++) v = Regex.Replace(v, @"\$\(([\w.]+)\)", m => props.TryGetValue(m.Groups[1].Value, out var pv) ? pv : m.Value); return v; }
    bool PropTrue(string name) => props.TryGetValue(name, out var v) && Resolve(v).Equals("true", StringComparison.OrdinalIgnoreCase);

    var tfms = Resolve(props.GetValueOrDefault("TargetFrameworks") ?? props.GetValueOrDefault("TargetFramework") ?? "")
        .Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
    foreach (var tfm in tfms)
        if (eol.Any(e => tfm.StartsWith(e, StringComparison.OrdinalIgnoreCase)) || tfm.StartsWith("netcoreapp", StringComparison.OrdinalIgnoreCase))
            Add(new("PRJ001", Sev.High, "Platform", rel, 0, $"Target framework {tfm} is out of support (no security patches).", "Upgrade to net10.0 (LTS). See references/upgrade.md.", tfm));
    // Lowest modern TFM major: a package must work on every targeted framework.
    var tfmMajors = tfms.Select(t => Regex.Match(t, @"^net(\d+)\.\d").Groups[1].Value).Where(s => s.Length > 0).Select(int.Parse).ToList();
    var tm = tfmMajors.Count > 0 ? tfmMajors.Min() : 0;

    if (!(props.TryGetValue("Nullable", out var nul) && Resolve(nul).Equals("enable", StringComparison.OrdinalIgnoreCase)))
        Add(new("PRJ002", Sev.Low, "Maintainability", rel, 0, "Nullable reference types not enabled.", "<Nullable>enable</Nullable> in Directory.Build.props, fix warnings incrementally.", ""));
    if (!PropTrue("TreatWarningsAsErrors"))
        Add(new("PRJ003", Sev.Low, "Maintainability", rel, 0, "Warnings are not errors; warnings accumulate.", "<TreatWarningsAsErrors>true</TreatWarningsAsErrors> once the build is clean.", ""));

    var efMajors = new List<int>(); var efProviders = new List<(string Id, int Major, string Ver)>();
    foreach (var pr in doc.Descendants().Where(e => e.Name.LocalName == "PackageReference"))
    {
        var id = (string?)pr.Attribute("Include") ?? (string?)pr.Attribute("Update");
        if (string.IsNullOrWhiteSpace(id)) continue;
        var rawVer = (string?)pr.Attribute("VersionOverride") ?? (string?)pr.Attribute("Version")
            ?? pr.Elements().FirstOrDefault(e => e.Name.LocalName is "Version" or "VersionOverride")?.Value
            ?? centralVersions.GetValueOrDefault(id) ?? "";
        var ver = Resolve(rawVer.Trim());
        var known = ver.Length > 0 && !ver.Contains("$(");
        if (known) { if (!packageVersions.TryGetValue(id, out var set)) packageVersions[id] = set = []; set.Add(ver); }
        var major = known && int.TryParse(ver.TrimStart('[', '(').Split('.')[0], out var mj) ? mj : -1;
        if (commercial.TryGetValue(id, out var lic))
            Add(new("PRJ004", major >= lic.From ? Sev.Medium : Sev.Low, "Licensing", rel, 0,
                major >= lic.From ? $"{id} {ver}: {lic.Note}." : $"{id} {ver}: last free major line; it no longer receives fixes ({lic.Note}).",
                "Confirm the license fits the organization, or replace (see SKILL.md Dependencies).", $"{id} {ver}"));
        if (id.Equals("Microsoft.EntityFrameworkCore.InMemory", StringComparison.OrdinalIgnoreCase))
            Add(new("PRJ005", Sev.Medium, "Testing", rel, 0, "EF InMemory provider referenced.", "Use the real database engine in tests.", id));
        if (id.Equals("Swashbuckle.AspNetCore", StringComparison.OrdinalIgnoreCase) && tm >= 9)
            Add(new("PRJ006", Sev.Low, "Maintainability", rel, 0, "Swashbuckle used; .NET 9+ has built-in OpenAPI generation.", "Consider Microsoft.AspNetCore.OpenApi (AddOpenApi/MapOpenApi) when touching this.", id));
        var isProvider = Regex.IsMatch(id, @"^(Npgsql\.EntityFrameworkCore\.PostgreSQL|Microsoft\.EntityFrameworkCore\.(SqlServer|Sqlite|Cosmos|InMemory)|Pomelo\.EntityFrameworkCore\.MySql|Oracle\.EntityFrameworkCore)$", RegexOptions.IgnoreCase);
        // Every Microsoft.EntityFrameworkCore.* package (providers included) ships on the EF Core version line.
        if (major > 0 && id.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.OrdinalIgnoreCase)) efMajors.Add(major);
        else if (major > 0 && isProvider) efProviders.Add((id, major, ver));   // third-party providers: Npgsql, Pomelo, Oracle
        // A package built for a newer runtime than the lowest TFM cannot restore/run there.
        // EF Core odd majors also support the previous LTS (EF 7 on net6, EF 9 on net8); ASP.NET Core packages do not.
        var isAspNet = id.StartsWith("Microsoft.AspNetCore.", StringComparison.OrdinalIgnoreCase);
        var isEfBand = id.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.OrdinalIgnoreCase) || id.StartsWith("Npgsql.EntityFrameworkCore", StringComparison.OrdinalIgnoreCase);
        if (tm >= 5 && major > tm && (isAspNet || isEfBand) && !(isEfBand && major == tm + 1 && major % 2 == 1))
            Add(new("PRJ008", Sev.High, "Platform", rel, 0, $"{id} {ver} targets a newer runtime than net{tm}.0.", "Use the package major that supports every target framework, or upgrade the TFM.", $"{id} {ver}"));
        if (!known && (isAspNet || isEfBand))
            Add(new("PRJ012", Sev.Low, "Platform", rel, 0, $"{id}: version could not be resolved statically ({(rawVer.Length == 0 ? "none" : rawVer)}).", "Check the effective version with `dotnet list package`.", id));
    }
    var efCoreMajor = efMajors.Count > 0 ? efMajors.Max() : -1;
    if (efMajors.Distinct().Count() > 1)
        Add(new("PRJ011", Sev.High, "Platform", rel, 0, $"Mixed EF Core majors in one project ({string.Join(", ", efMajors.Distinct().Order())}).", "All Microsoft.EntityFrameworkCore.* packages on one version.", ""));
    foreach (var p in efProviders.Where(p => efCoreMajor > 0 && p.Major != efCoreMajor))
        Add(new("PRJ011", Sev.High, "Platform", rel, 0, $"EF provider {p.Id} {p.Ver} does not match EF Core major {efCoreMajor}.", "Provider major must equal the EF Core major.", $"{p.Id} {p.Ver}"));
}foreach (var (id, vers) in packageVersions.Where(kv => kv.Value.Count > 1))
    Add(new("PRJ010", Sev.Medium, "Maintainability", "(repo)", 0, $"{id} referenced with different versions across projects: {string.Join(", ", vers.Order())}.", "Central package management (Directory.Packages.props) with one version.", id));
if (projFiles.Count > 1 && !hasCpm)
    Add(new("PRJ009", Sev.Low, "Maintainability", "(repo)", 0, "No central package management; versions drift between projects.", "Add Directory.Packages.props (templates/).", ""));

// Tests wired into solutions and CI?
var slnText = string.Join('\n', Files("*.sln", "*.slnx").Select(File.ReadAllText)).Replace('\\', '/');
foreach (var tp in testProjects)
    if (slnText.Length > 0 && !slnText.Contains(Path.GetFileName(tp), StringComparison.OrdinalIgnoreCase))
        Add(new("REP010", Sev.Medium, "Testing", Rel(tp), 0, "Test project is not part of any solution, so `dotnet test <solution>` (and IDE test runs of the solution) silently skip it.", "dotnet sln add the test project; make sure CI runs it.", ""));
var ciFiles = Files("*.yml", "*.yaml").Where(f => Rel(f).StartsWith(".github/workflows/", StringComparison.OrdinalIgnoreCase) || Rel(f).Contains("azure-pipelines", StringComparison.OrdinalIgnoreCase) || Rel(f).EndsWith(".gitlab-ci.yml", StringComparison.OrdinalIgnoreCase)).ToList();
if (ciFiles.Count > 0 && testProjects.Count > 0 && !ciFiles.Any(f => Regex.IsMatch(File.ReadAllText(f), @"dotnet\s+test|DotNetCoreCLI@\d[\s\S]{0,200}command:\s*'?test")))
    Add(new("REP011", Sev.High, "Testing", Rel(ciFiles[0]), 0, "CI pipelines never run `dotnet test`; tests can rot and broken code can ship.", "Add a test step (with a real database service) that gates deploys.", ""));

// ---------- configuration files ----------
foreach (var cf in Files("appsettings*.json", "*.env", ".env", "docker-compose*.yml", "docker-compose*.yaml"))
{
    var rel = Rel(cf);
    var isDev = Regex.IsMatch(rel, @"(?i)development|local|example|sample|template|test");
    var lines = File.ReadAllLines(cf);
    for (var i = 0; i < lines.Length; i++)
    {
        var l = lines[i];
        var pw = Regex.Match(l, @"(?i)(Password|Pwd)\s*=\s*([^;""\s]+)");
        if (pw.Success && !Regex.IsMatch(pw.Groups[2].Value, @"^(\$\{?|\{|<|\*|#|changeme|your|placeholder)", RegexOptions.IgnoreCase))
            Add(new("CFG001", isDev ? Sev.Low : Sev.Critical, "Security", rel, i + 1, "Password in a committed configuration file.",
                "user-secrets locally, env vars / secret store when deployed; rotate the credential.", RedactSecret(l.Trim())));
        var yamlPw = Regex.Match(l, @"(?i)^\s*-?\s*(\w*(PASSWORD|SECRET|API_KEY|APIKEY|TOKEN)\w*)\s*[:=]\s*['""]?([^'""\s$]{6,})");
        if (!pw.Success && yamlPw.Success && !Regex.IsMatch(yamlPw.Groups[3].Value, @"^(\$\{?|\{|<|changeme|your|placeholder)", RegexOptions.IgnoreCase) && !rel.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            Add(new("CFG001", isDev ? Sev.Low : Sev.Critical, "Security", rel, i + 1, "Secret value committed in compose/env file.",
                "Reference ${VAR} from an untracked .env or a secret store; rotate the credential.", RedactSecret(l.Trim())));
        var key = Regex.Match(l, @"(?i)""\w*(secret|signingkey|apikey|api_key|clientsecret|privatekey|accesskey|token|password)\w*""\s*:\s*""([^""]{8,})""");
        if (key.Success && !Regex.IsMatch(key.Groups[2].Value, @"^(\$\{?|\{|<|changeme|your|placeholder|https?://|REPLACE|SET_|xxx)", RegexOptions.IgnoreCase))
            Add(new("CFG002", isDev ? Sev.Low : Sev.High, "Security", rel, i + 1, "Secret-like value in a committed configuration file.",
                "Move to a secret store / env var; keep empty placeholders in appsettings. Rotate if real.", RedactSecret(l.Trim())));
    }
}

// ---------- repo-level capabilities ----------
var hasWeb = Regex.IsMatch(code, @"WebApplication\.Create(Slim)?Builder|AddControllers\s*\(|UseStartup<");
if (hasWeb)
{
    void Missing(string id, Sev s, string cat, string pattern, string msg, string fix)
    { if (!Regex.IsMatch(code, pattern, RegexOptions.Multiline)) Add(new(id, s, cat, "(repo)", 0, msg, fix, "")); }
    Missing("REP001", Sev.Medium, "Security", @"FallbackPolicy|SetFallbackPolicy|MapControllers\s*\(\s*\)\s*\.RequireAuthorization",
        "No authorization fallback policy: endpoints are public unless each one remembers [Authorize].", "SetFallbackPolicy(RequireAuthenticatedUser) and opt out with AllowAnonymous.");
    Missing("REP002", Sev.Low, "Reliability", @"AddHealthChecks\s*\(", "No health checks.", "AddHealthChecks + /health/live and /health/ready.");
    Missing("REP003", Sev.Low, "Security", @"AddRateLimiter\s*\(|AspNetCoreRateLimit|UseIpRateLimiting", "No rate limiting.", "AddRateLimiter, at least on auth and expensive endpoints.");
    Missing("REP004", Sev.Low, "API", @"AddProblemDetails\s*\(|IExceptionHandler", "No ProblemDetails error contract.", "AddProblemDetails + IExceptionHandler.");
    Missing("REP005", Sev.Low, "Reliability", @"ValidateOnStart\s*\(|ValidateDataAnnotations\s*\(", "Options are not validated at startup.", "AddOptions<T>().Bind(...).ValidateDataAnnotations().ValidateOnStart().");
    Missing("REP006", Sev.Low, "Observability", @"AddOpenTelemetry\s*\(|UseSerilog|AddApplicationInsights|Serilog|AddJsonConsole\s*\(|NLog", "No tracing/metrics/structured logging pipeline configured.", "OpenTelemetry (traces, metrics, logs) with OTLP exporter.");
}
if (testProjects.Count == 0) Add(new("REP007", Sev.High, "Testing", "(repo)", 0, "No test project found.", "Add integration tests (WebApplicationFactory + real DB) for the critical paths.", ""));
if (!Files(".editorconfig").Any()) Add(new("REP008", Sev.Low, "Maintainability", "(repo)", 0, "No .editorconfig.", "Copy templates/.editorconfig.", ""));
if (!Files("global.json").Any()) Add(new("REP009", Sev.Low, "Maintainability", "(repo)", 0, "No global.json; builds float across SDK versions.", "Pin the SDK with rollForward latestFeature.", ""));
foreach (var df in Files("Dockerfile", "*.Dockerfile", "Dockerfile.*"))
{
    var d = File.ReadAllText(df);
    if (Regex.IsMatch(d, @"FROM\s+mcr\.microsoft\.com/dotnet/(aspnet|runtime)", RegexOptions.IgnoreCase) && !Regex.IsMatch(d, @"^\s*USER\s+", RegexOptions.Multiline | RegexOptions.IgnoreCase) && !d.Contains("chiseled", StringComparison.OrdinalIgnoreCase))
        Add(new("DKR001", Sev.Medium, "Security", Rel(df), 0, "Container runs as root.", "USER $APP_UID (built into .NET 8+ images) or a chiseled image.", ""));
    foreach (Match m in Regex.Matches(d, @"mcr\.microsoft\.com/dotnet/\w+:(\d+)\.\d"))
        if (int.TryParse(m.Groups[1].Value, out var v) && v < 10)
            Add(new("DKR002", Sev.High, "Platform", Rel(df), 0, $"Base image .NET {v} is out of support.", "Move to the 10.0 images.", m.Value));
}

// ---------- scoring & output ----------
// Score: 100 minus severity weights, each rule counted at most 3 times so one noisy rule cannot dominate.
// It is a coarse trend indicator for the same repo over time, not a cross-repo grade.
var weights = new Dictionary<Sev, int> { [Sev.Critical] = 15, [Sev.High] = 7, [Sev.Medium] = 3, [Sev.Low] = 1 };
var penalty = findings.GroupBy(f => (f.Rule, f.Severity)).Sum(g => Math.Min(g.Count(), 3) * weights[g.Key.Severity]);
var score = Math.Max(0, 100 - penalty);
var counts = Enum.GetValues<Sev>().ToDictionary(s => s, s => findings.Count(f => f.Severity == s));
var kloc = Math.Max(1, codeLines / 1000.0);
var density = Math.Round((counts[Sev.Critical] + counts[Sev.High]) / kloc, 2);

var md = new StringBuilder();
md.AppendLine($"# dotnet-audit report\n\nRepository: `{root}`  ");
md.AppendLine($"Scanned: {csFiles.Count} C# files ({codeLines:N0} non-test lines), {projFiles.Count} projects  ");
md.AppendLine($"Score: **{score}/100** (Critical {counts[Sev.Critical]}, High {counts[Sev.High]}, Medium {counts[Sev.Medium]}, Low {counts[Sev.Low]}; Critical+High per KLOC {density}; suppressed {suppressedCount})\n");
md.AppendLine("Static findings are leads. Verify each by reading the code; then walk references/review-checklist.md for design-level issues the scanner cannot see.\n");
foreach (var sev in Enum.GetValues<Sev>())
{
    var group = findings.Where(f => f.Severity == sev).OrderBy(f => f.Rule).ThenBy(f => f.File).ThenBy(f => f.Line).ToList();
    if (group.Count == 0) continue;
    md.AppendLine($"## {sev} ({group.Count})\n");
    md.AppendLine("| Rule | Area | Location | Finding | Fix |\n|---|---|---|---|---|");
    foreach (var f in group)
        md.AppendLine($"| {f.Rule} | {f.Category} | `{f.File}{(f.Line > 0 ? ":" + f.Line : "")}` | {Esc(f.Message)}{(string.IsNullOrEmpty(f.Snippet) ? "" : $"<br><code>{Esc(f.Snippet)}</code>")} | {Esc(f.Fix)} |");
    md.AppendLine();
}

Console.WriteLine($"dotnet-audit: score {score}/100 | Critical {counts[Sev.Critical]} | High {counts[Sev.High]} | Medium {counts[Sev.Medium]} | Low {counts[Sev.Low]} | C+H/KLOC {density} | suppressed {suppressedCount}");
foreach (var g in findings.GroupBy(f => (f.Rule, f.Severity, f.Message)).OrderBy(g => g.Key.Severity).ThenByDescending(g => g.Count()))
    Console.WriteLine($"  [{g.Key.Severity,-8}] {g.Key.Rule} x{g.Count(),-4} {g.Key.Message}  e.g. {g.First().File}{(g.First().Line > 0 ? ":" + g.First().Line : "")}");
if (mdOut is not null) { File.WriteAllText(mdOut, md.ToString()); Console.WriteLine($"Markdown report: {Path.GetFullPath(mdOut)}"); }
if (jsonOut is not null)
{
    File.WriteAllText(jsonOut, JsonSerializer.Serialize(new { root, score, density, suppressed = suppressedCount, counts = counts.ToDictionary(k => k.Key.ToString(), v => v.Value), findings = findings.Select(f => new { f.Rule, Severity = f.Severity.ToString(), f.Category, f.File, f.Line, f.Message, f.Fix, f.Snippet }) },
        new JsonSerializerOptions { WriteIndented = true }));
    Console.WriteLine($"JSON report: {Path.GetFullPath(jsonOut)}");
}

var threshold = failOn switch { "critical" => (int)Sev.Critical, "high" => (int)Sev.High, "medium" => (int)Sev.Medium, _ => -1 };
return threshold >= 0 && findings.Any(f => (int)f.Severity <= threshold) ? 2 : 0;

// ---------- helpers ----------
static bool InComment(SyntaxNode root, int pos)
{
    var trivia = root.FindTrivia(pos, findInsideTrivia: true);
    return trivia.IsKind(SyntaxKind.SingleLineCommentTrivia) || trivia.IsKind(SyntaxKind.MultiLineCommentTrivia)
        || trivia.IsKind(SyntaxKind.SingleLineDocumentationCommentTrivia) || trivia.IsKind(SyntaxKind.MultiLineDocumentationCommentTrivia)
        || trivia.IsKind(SyntaxKind.DisabledTextTrivia)
        || root.FindToken(pos, findInsideTrivia: true).Parent?.FirstAncestorOrSelf<DocumentationCommentTriviaSyntax>() is not null;
}
static bool IsInsideString(SyntaxToken t) =>
    t.IsKind(SyntaxKind.StringLiteralToken) || t.IsKind(SyntaxKind.InterpolatedStringTextToken) || t.IsKind(SyntaxKind.MultiLineRawStringLiteralToken)
    || t.IsKind(SyntaxKind.SingleLineRawStringLiteralToken) || t.IsKind(SyntaxKind.CharacterLiteralToken);
static bool InAsyncCode(SyntaxToken t)
{
    foreach (var n in t.Parent?.AncestorsAndSelf() ?? [])
        switch (n)
        {
            case AnonymousFunctionExpressionSyntax f: return f.AsyncKeyword.IsKind(SyntaxKind.AsyncKeyword);
            case LocalFunctionStatementSyntax lf: return lf.Modifiers.Any(SyntaxKind.AsyncKeyword);
            case MethodDeclarationSyntax md: return md.Modifiers.Any(SyntaxKind.AsyncKeyword);
            case BaseMethodDeclarationSyntax or AccessorDeclarationSyntax: return false;
        }
    return false;
}
static bool IsDevGuarded(SyntaxToken t)
{
    // Suppress only when the branch containing the token can run ONLY in Development. Unknown => report.
    foreach (var n in t.Parent?.AncestorsAndSelf() ?? [])
    {
        if (n is IfStatementSyntax ifs)
        {
            var (whenTrue, whenFalse) = DevImplies(ifs.Condition);
            if (whenTrue && ifs.Statement.Span.Contains(t.Span)) return true;
            if (whenFalse && ifs.Else is not null && ifs.Else.Span.Contains(t.Span)) return true;
        }
        else if (n is ConditionalExpressionSyntax ce)
        {
            var (whenTrue, whenFalse) = DevImplies(ce.Condition);
            if (whenTrue && ce.WhenTrue.Span.Contains(t.Span)) return true;
            if (whenFalse && ce.WhenFalse.Span.Contains(t.Span)) return true;
        }
    }
    return false;
}
// T: "condition is true"  implies Development.
// F: "condition is false" implies Development.
// Sound rules: !x swaps; a&&b: T = Ta||Tb, F = Fa&&Fb; a||b: T = Ta&&Tb, F = Fa||Fb. Unknown => (false, false).
static (bool T, bool F) DevImplies(ExpressionSyntax e)
{
    switch (e)
    {
        case ParenthesizedExpressionSyntax p: return DevImplies(p.Expression);
        case PrefixUnaryExpressionSyntax u when u.IsKind(SyntaxKind.LogicalNotExpression):
            { var (t, f) = DevImplies(u.Operand); return (f, t); }
        case BinaryExpressionSyntax b when b.IsKind(SyntaxKind.LogicalAndExpression):
            { var l = DevImplies(b.Left); var r = DevImplies(b.Right); return (l.T || r.T, l.F && r.F); }
        case BinaryExpressionSyntax b when b.IsKind(SyntaxKind.LogicalOrExpression):
            { var l = DevImplies(b.Left); var r = DevImplies(b.Right); return (l.T && r.T, l.F || r.F); }
        case BinaryExpressionSyntax b when b.IsKind(SyntaxKind.EqualsExpression) || b.IsKind(SyntaxKind.NotEqualsExpression):
            {
                var eq = b.IsKind(SyntaxKind.EqualsExpression);
                if (IsDevName(b.Left) || IsDevName(b.Right)) return eq ? (true, false) : (false, true);
                // env.IsDevelopment() == true / false (either side)
                foreach (var (call, other) in new[] { (b.Left, b.Right), (b.Right, b.Left) })
                {
                    var inner = DevImplies(call);
                    if ((inner.T || inner.F) && other is LiteralExpressionSyntax lit && (lit.IsKind(SyntaxKind.TrueLiteralExpression) || lit.IsKind(SyntaxKind.FalseLiteralExpression)))
                    {
                        var same = lit.IsKind(SyntaxKind.TrueLiteralExpression) == eq;
                        return same ? inner : (inner.F, inner.T);
                    }
                }
                return (false, false);
            }
        case InvocationExpressionSyntax inv:
            {
                var name = inv.Expression is MemberAccessExpressionSyntax ma ? ma.Name.Identifier.Text : inv.Expression.ToString();
                if (name == "IsDevelopment") return (true, false);
                if (name == "IsEnvironment" && inv.ArgumentList.Arguments.Count == 1 && IsDevName(inv.ArgumentList.Arguments[0].Expression)) return (true, false);
                if (name == "Equals" && inv.ArgumentList.Arguments.Any(a => IsDevName(a.Expression))) return (true, false);
                return (false, false);   // IsProduction/IsStaging: "not production" does not imply Development
            }
        default: return (false, false);
    }
}static bool IsDevName(ExpressionSyntax e) =>
    (e is LiteralExpressionSyntax l && l.Token.ValueText.Equals("Development", StringComparison.OrdinalIgnoreCase))
    || e.ToString().EndsWith("Environments.Development", StringComparison.Ordinal);static bool Suppressed(Microsoft.CodeAnalysis.Text.TextLineCollection lines, int i, string rule)
{
    bool Has(int k) => k >= 0 && k < lines.Count && Regex.IsMatch(lines[k].ToString(), $@"audit-ignore\b[^\n]*\b{rule}\b|audit-ignore\s*$", RegexOptions.IgnoreCase);
    // Same line, or a comment-only line directly above.
    return Has(i) || (i > 0 && lines[i - 1].ToString().TrimStart().StartsWith("//", StringComparison.Ordinal) && Has(i - 1));
}
static string Trunc(string s) => s.Length > 160 ? s[..160] + "..." : s;
static string RedactSecret(string line)
{
    // Keep at most the first 2 characters of any value that follows a secret-like key; if nothing matched, drop the line.
    var red = Regex.Replace(line, @"(?i)(\b\w*(?:password|passwd|pwd|secret|key|token|credential)\w*[""']?\s*[=:]\s*[""']?)([^""';,\s]{1,2})[^""';,\s]*", "$1$2****");
    return red == line ? "(value redacted)" : Trunc(red);
}
static string Esc(string s) => s.Replace("|", "\\|").Replace("<", "&lt;").Replace(">", "&gt;");

enum Sev { Critical, High, Medium, Low }
sealed record Finding(string Rule, Sev Severity, string Category, string File, int Line, string Message, string Fix, string Snippet);
sealed record Rule(string Id, Sev Severity, string Category, string Pattern, RegexOptions Options, string Message, string Fix,
    bool SkipTests = false, Func<string, bool>? LineFilter = null, Func<string, bool>? FileFilter = null,
    bool InString = false, bool AsyncOnly = false, bool DevGuardOk = false, bool Secret = false, bool OncePerFile = false, bool StatementScope = false)
{
    public Regex Regex { get; } = new(Pattern, Options);
}
