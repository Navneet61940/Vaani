using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using VAANI.Agents.Build;
using VAANI.Core.Models;
using VAANI.Security;

namespace VAANI.Agents;

public sealed record CodeSymbolInfo(string FilePath, string Language, string Kind, string Name, int LineNumber);

public sealed record DependencyEdge(string SourceFile, string TargetDependency);

public sealed record RepoAnalysisSummary(
    string RepoRoot,
    int FilesScanned,
    IReadOnlyList<CodeSymbolInfo> Symbols,
    IReadOnlyList<DependencyEdge> Dependencies);

public sealed record ErrorClassificationResult(
    string Category, // CSharpCompiler | TypeScriptCompiler | PythonRuntime | BuildOrLinker | TestFailure | Unknown
    string ErrorCode,
    string Summary,
    string DeterministicGuidance);

public sealed record ProcessExecutionOutcome(
    bool Succeeded,
    int ExitCode,
    string Command,
    string StdOut,
    string StdErr,
    long ElapsedMs,
    DevToolDecision? Refusal = null);

public sealed record WebScaffoldOutcome(
    bool Succeeded,
    string OutputDirectory,
    string AppType,
    IReadOnlyList<string> VerifiedFiles,
    int JsSymbolsIndexed,
    bool JsSyntaxValid,
    string Detail);

/// <summary>
/// Stage 4 (Module E): Model-Independent Deterministic Autonomous Development Engine.
/// Executes repository scanning, multi-language symbol/AST extraction, dependency graphing,
/// deterministic error classification, line diffs, template code generation with backup+VOE,
/// automated build/test execution, and safe Git operations EVEN WHEN NO LLM IS LOADED.
/// </summary>
public sealed partial class AutonomousDevEngine
{
    [GeneratedRegex(@"^\s*(?:public|private|internal|protected|static|sealed|abstract|partial|\s)*(class|interface|record|struct|enum)\s+([A-Za-z_][A-Za-z0-9_]*)", RegexOptions.Compiled)]
    private static partial Regex CSharpTypeRegex();

    [GeneratedRegex(@"^\s*(?:export\s+)?(?:default\s+)?(?:async\s+)?(class|interface|function)\s+([A-Za-z_][A-Za-z0-9_]*)", RegexOptions.Compiled)]
    private static partial Regex JsTsSymbolRegex();

    [GeneratedRegex(@"^\s*(?:async\s+)?(class|def)\s+([A-Za-z_][A-Za-z0-9_]*)", RegexOptions.Compiled)]
    private static partial Regex PythonSymbolRegex();

    [GeneratedRegex(@"^\s*(class|struct)\s+([A-Za-z_][A-Za-z0-9_]*)", RegexOptions.Compiled)]
    private static partial Regex CppSymbolRegex();

    [GeneratedRegex(@"^\s*(?:abstract\s+|final\s+|sealed\s+|base\s+|mixin\s+)?(class|mixin|enum|extension)\s+([A-Za-z_][A-Za-z0-9_]*)", RegexOptions.Compiled)]
    private static partial Regex DartSymbolRegex();

    private readonly CodingAssistantService _coding;
    private readonly PermissionManager _permissions;
    private readonly AuditLogService _audit;

    /// <summary>Syntax/build checks for generated files (native structural check; the user's own toolchain only if installed).</summary>
    public IBuildCheckRunner Checks { get; }

    /// <summary>SEC-07: user-controlled dev-tool allowlist (setting 'devtools.allowed'; default dotnet + git).</summary>
    public DevToolPolicy ToolPolicy { get; }

    public AutonomousDevEngine(CodingAssistantService coding, PermissionManager permissions, AuditLogService audit, IBuildCheckRunner? checks = null, DevToolPolicy? toolPolicy = null)
    {
        ToolPolicy = toolPolicy ?? DevToolPolicy.Default;
        Checks = checks ?? new DefaultBuildCheckRunner(policy: ToolPolicy);
        _coding = coding;
        _permissions = permissions;
        _audit = audit;
    }

    public RepoAnalysisSummary ScanAndIndexRepository(string repoRoot, int maxFiles = 200)
    {
        var relFiles = _coding.ListRepositoryFiles(repoRoot, maxFiles);
        var fullRoot = Path.GetFullPath(repoRoot);
        var symbols = new List<CodeSymbolInfo>();
        var deps = new List<DependencyEdge>();

        foreach (var rel in relFiles)
        {
            var full = Path.Combine(fullRoot, rel);
            if (!File.Exists(full)) continue;
            var ext = Path.GetExtension(full).ToLowerInvariant();
            var lang = ext switch
            {
                ".cs" => "csharp",
                ".ts" or ".tsx" => "typescript",
                ".js" => "javascript",
                ".py" => "python",
                ".cpp" or ".h" or ".hpp" => "cpp",
                ".dart" => "dart",
                ".kt" => "kotlin",
                ".swift" => "swift",
                _ => "other"
            };
            if (lang == "other") continue;

            string[] lines;
            try { lines = File.ReadAllLines(full); } catch { continue; }

            for (int i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                if (lang == "csharp")
                {
                    var m = CSharpTypeRegex().Match(line);
                    if (m.Success) symbols.Add(new CodeSymbolInfo(rel, lang, m.Groups[1].Value, m.Groups[2].Value, i + 1));
                    if (line.TrimStart().StartsWith("using ", StringComparison.Ordinal) && line.TrimEnd().EndsWith(';'))
                    {
                        var dep = line.Trim().Replace("using ", "").TrimEnd(';').Trim();
                        if (!string.IsNullOrWhiteSpace(dep)) deps.Add(new DependencyEdge(rel, dep));
                    }
                }
                else if (lang is "typescript" or "javascript")
                {
                    var m = JsTsSymbolRegex().Match(line);
                    if (m.Success) symbols.Add(new CodeSymbolInfo(rel, lang, m.Groups[1].Value, m.Groups[2].Value, i + 1));
                    var im = Regex.Match(line, @"from\s+['""]([^'""]+)['""]");
                    if (im.Success) deps.Add(new DependencyEdge(rel, im.Groups[1].Value));
                }
                else if (lang == "python")
                {
                    var m = PythonSymbolRegex().Match(line);
                    if (m.Success) symbols.Add(new CodeSymbolInfo(rel, lang, m.Groups[1].Value, m.Groups[2].Value, i + 1));
                    var im = Regex.Match(line, @"^\s*(?:from|import)\s+([A-Za-z0-9_\.]+)");
                    if (im.Success) deps.Add(new DependencyEdge(rel, im.Groups[1].Value));
                }
                else if (lang == "cpp")
                {
                    var m = CppSymbolRegex().Match(line);
                    if (m.Success) symbols.Add(new CodeSymbolInfo(rel, lang, m.Groups[1].Value, m.Groups[2].Value, i + 1));
                    var im = Regex.Match(line, @"^\s*#include\s+[<""]([^>""]+)[>""]");
                    if (im.Success) deps.Add(new DependencyEdge(rel, im.Groups[1].Value));
                }
                else if (lang is "dart" or "kotlin" or "swift")
                {
                    var m = DartSymbolRegex().Match(line);
                    if (m.Success) symbols.Add(new CodeSymbolInfo(rel, lang, m.Groups[1].Value, m.Groups[2].Value, i + 1));
                    var im = Regex.Match(line, @"^\s*import\s+['""]?([^'""\s;]+)['""]?");
                    if (im.Success) deps.Add(new DependencyEdge(rel, im.Groups[1].Value));
                }
            }
        }

        return new RepoAnalysisSummary(fullRoot, relFiles.Count, symbols, deps);
    }

    public static ErrorClassificationResult ClassifyError(string errorText)
    {
        if (string.IsNullOrWhiteSpace(errorText))
            return new ErrorClassificationResult("Unknown", "NONE", "No error text provided.", "Inspect build or runtime logs.");

        var cs = Regex.Match(errorText, @"error\s+(CS\d{4}):\s*([^\r\n]+)");
        if (cs.Success)
        {
            return new ErrorClassificationResult("CSharpCompiler", cs.Groups[1].Value, cs.Groups[2].Value.Trim(),
                "Check missing `using` directives, method signatures, or project references in the target `.csproj`.");
        }

        var ts = Regex.Match(errorText, @"error\s+(TS\d{4}):\s*([^\r\n]+)");
        if (ts.Success)
        {
            return new ErrorClassificationResult("TypeScriptCompiler", ts.Groups[1].Value, ts.Groups[2].Value.Trim(),
                "Check TypeScript type annotations, module exports, and tsconfig paths.");
        }

        var py = Regex.Match(errorText, @"(SyntaxError|ModuleNotFoundError|ImportError|TypeError|AttributeError|RecursionError|KeyError|ValueError|ZeroDivisionError):\s*([^\r\n]+)");
        if (py.Success)
        {
            return new ErrorClassificationResult("PythonRuntime", py.Groups[1].Value, py.Groups[2].Value.Trim(),
                "Verify Python package installation, base cases, dictionary keys, and module import paths.");
        }

        var cpp = Regex.Match(errorText, @"error\s+(LNK\d{4}|C\d{4}):\s*([^\r\n]+)");
        if (cpp.Success)
        {
            return new ErrorClassificationResult("CppCompilerOrLinker", cpp.Groups[1].Value, cpp.Groups[2].Value.Trim(),
                "Check missing C++ headers, symbol definitions, or linker library flags.");
        }

        if (errorText.Contains("Failed!", StringComparison.OrdinalIgnoreCase) || errorText.Contains("Assert.", StringComparison.OrdinalIgnoreCase))
        {
            return new ErrorClassificationResult("TestFailure", "TEST_ASSERT", "Automated unit/integration test assertion failed.",
                "Inspect the failing test stack trace and compare expected vs actual values.");
        }

        return new ErrorClassificationResult("BuildOrLinker", "BUILD_ERR", errorText.Trim()[..Math.Min(160, errorText.Trim().Length)],
            "Inspect full build output and exit code.");
    }

    public static string ComputeLineDiff(string beforeText, string afterText)
    {
        var a = (beforeText ?? "").Replace("\r\n", "\n").Split('\n');
        var b = (afterText ?? "").Replace("\r\n", "\n").Split('\n');
        var sb = new StringBuilder();
        int max = Math.Max(a.Length, b.Length);
        for (int i = 0; i < max; i++)
        {
            var la = i < a.Length ? a[i] : null;
            var lb = i < b.Length ? b[i] : null;
            if (la == lb) continue;
            if (la is not null) sb.AppendLine($"- L{i + 1}: {la}");
            if (lb is not null) sb.AppendLine($"+ L{i + 1}: {lb}");
        }
        return sb.Length == 0 ? "(no differences)" : sb.ToString().TrimEnd();
    }

    public Task<CodingEditOutcome> GenerateTemplateDocumentAsync(
        string repoRoot,
        string relativePath,
        string templateContent,
        bool explicitUserApproved,
        CancellationToken ct = default,
        string? secondaryPin = null)
        => _coding.ApplyApprovedEditWithBackupAsync(repoRoot, relativePath, templateContent, explicitUserApproved, ct, secondaryPin);

    /// <summary>
    /// Deterministic zero-LLM web application scaffolder: generates a complete, working HTML/CSS/JS
    /// site (e.g. "ecommerce" or "landing") into outputDir with Level 4 approval, VOE read-back
    /// verification, JS symbol indexing, and optional `node --check` syntax validation.
    /// </summary>
    public async Task<WebScaffoldOutcome> ScaffoldWebAppAsync(
        string outputDir,
        string appType,
        string siteTitle,
        string? liveProductsJson = null,
        bool explicitUserApproved = false,
        CancellationToken ct = default,
        string? secondaryPin = null)
    {
        if (!explicitUserApproved)
        {
            return new WebScaffoldOutcome(false, outputDir, appType, Array.Empty<string>(), 0, false,
                "Level 4 explicit user approval is required to scaffold files on disk.");
        }

        var fullDir = Path.GetFullPath(outputDir);
        Directory.CreateDirectory(fullDir);
        var normalizedType = string.IsNullOrWhiteSpace(appType) ? "ecommerce" : appType.Trim().ToLowerInvariant();
        var title = string.IsNullOrWhiteSpace(siteTitle) ? "VAANI Storefront" : siteTitle.Trim();

        var defaultProductsJson = """
[
  {"id":1,"title":"Precision Carbon Watch","category":"watches","price":149.00,"oldPrice":199.00,"rating":4.9,"reviews":214,"badge":"Bestseller","accent":"#38bdf8","icon":"watch","description":"Lightweight matte carbon timepiece with sapphire crystal and 100m water resistance."},
  {"id":2,"title":"Acoustic Studio Headphones","category":"audio","price":219.00,"oldPrice":279.00,"rating":4.9,"reviews":342,"badge":"Top Rated","accent":"#a78bfa","icon":"headphones","description":"Active noise-cancelling closed-back studio headphones with 42-hour battery."},
  {"id":3,"title":"Minimalist Desk Lamp","category":"workspace","price":68.50,"oldPrice":89.00,"rating":4.7,"reviews":128,"badge":"New","accent":"#34d399","icon":"lamp","description":"Stepless color-temperature architectural LED lamp with milled aluminum arm."},
  {"id":4,"title":"Mechanical 75% Keyboard","category":"workspace","price":129.00,"oldPrice":159.00,"rating":4.8,"reviews":419,"badge":"Hot","accent":"#f472b6","icon":"keyboard","description":"Hot-swappable gasket-mount CNC aluminum tactile keyboard with wireless tri-mode."},
  {"id":5,"title":"Chrono Titanium Smartwatch","category":"wearables","price":299.00,"oldPrice":349.00,"rating":4.8,"reviews":186,"badge":"Pro","accent":"#60a5fa","icon":"watch","description":"AMOLED LTPO display, dual-band GPS, ECG health tracking, and 7-day battery."},
  {"id":6,"title":"Spatial Hi-Fi Earbuds Pro","category":"audio","price":159.00,"oldPrice":199.00,"rating":4.8,"reviews":295,"badge":"20% Off","accent":"#22d3ee","icon":"earbuds","description":"Lossless adaptive ANC earbuds with personalized spatial audio and MagSafe case."},
  {"id":7,"title":"4K UltraSharp Webcam","category":"workspace","price":139.00,"oldPrice":179.00,"rating":4.7,"reviews":164,"badge":"Creator","accent":"#fbbf24","icon":"camera","description":"Sony STARVIS 4K sensor with AI auto-framing and dual studio beam-forming mics."},
  {"id":8,"title":"Smart Ambient Light Bar","category":"smart-home","price":79.00,"oldPrice":99.00,"rating":4.6,"reviews":209,"badge":"Deal","accent":"#c084fc","icon":"lamp","description":"16M RGBIC desk & monitor ambient lighting with music sync and app scenes."},
  {"id":9,"title":"GaN 140W Travel Charger","category":"workspace","price":84.00,"oldPrice":109.00,"rating":4.9,"reviews":512,"badge":"Bestseller","accent":"#34d399","icon":"bolt","description":"Compact 4-port USB-C PD 3.1 GaN fast charger for laptops, tablets, and phones."},
  {"id":10,"title":"Aero Smart Fitness Ring","category":"wearables","price":249.00,"oldPrice":299.00,"rating":4.8,"reviews":143,"badge":"New","accent":"#38bdf8","icon":"ring","description":"Featherweight titanium sleep, HRV, readiness, and workout tracker ring."},
  {"id":11,"title":"Portable Hi-Res DAC Speaker","category":"audio","price":189.00,"oldPrice":239.00,"rating":4.8,"reviews":177,"badge":"21% Off","accent":"#fb7185","icon":"speaker","description":"360-degree dual-woofer acoustic speaker with IP67 waterproofing and 24h playtime."},
  {"id":12,"title":"AirPure Smart HEPA Purifier","category":"smart-home","price":179.00,"oldPrice":229.00,"rating":4.7,"reviews":231,"badge":"Eco","accent":"#2dd4bf","icon":"home","description":"Whisper-quiet 22dB True HEPA H13 air purifier with PM2.5 laser sensor."}
]
""";
        var productsPayload = string.IsNullOrWhiteSpace(liveProductsJson) ? defaultProductsJson : liveProductsJson;

        var html = $$"""
<!DOCTYPE html>
<html lang="en">
<head>
  <meta charset="UTF-8" />
  <meta name="viewport" content="width=device-width, initial-scale=1.0" />
  <title>{{title}}</title>
  <link rel="stylesheet" href="styles.css" />
</head>
<body>
  <header class="navbar">
    <div class="nav-inner">
      <a href="#top" class="brand"><span class="brand-dot"></span>{{title}}</a>
      <nav class="nav-links" aria-label="Main Navigation">
        <a href="#top" class="active" data-nav="all">Home</a>
        <a href="#catalog" data-nav="all">Shop</a>
        <a href="#catalog" data-nav="deals">Flash Deals</a>
        <a href="#catalog" data-nav="audio">Audio</a>
        <a href="#catalog" data-nav="workspace">Workspace</a>
        <a href="#footer">Support</a>
      </nav>
      <div class="nav-actions">
        <input id="searchInput" type="search" placeholder="Search 12+ products..." />
        <button id="wishlistNavBtn" class="ghost-btn" type="button" title="Wishlist">&#9825; <span id="wishlistCount">0</span></button>
        <button id="ordersNavBtn" class="ghost-btn" type="button" title="Orders">Orders (<span id="ordersCount">0</span>)</button>
        <button id="cartBtn" class="primary-btn" type="button">Cart (<span id="cartCount">0</span>)</button>
      </div>
    </div>
  </header>

  <section id="top" class="hero">
    <div class="hero-inner">
      <div class="hero-copy">
        <span class="hero-pill">NEW SEASON COLLECTION &middot; USE CODE VAANI10 FOR 10% OFF</span>
        <h1>Precision Tech &amp; Modern Essentials, Crafted for Everyday Excellence.</h1>
        <p>Explore curated audio, workspace gear, wearables, and smart-home essentials with instant search, wishlist, promo codes, and seamless checkout.</p>
        <div class="hero-ctas">
          <a href="#catalog" class="primary-btn">Shop Collection</a>
          <button id="heroDealsBtn" class="ghost-btn" type="button">Explore Flash Deals</button>
        </div>
      </div>
      <div class="hero-stats">
        <div class="stat"><strong>12+</strong><span>Curated Products</span></div>
        <div class="stat"><strong>4.8&#9733;</strong><span>Customer Rating</span></div>
        <div class="stat"><strong>24h</strong><span>Express Dispatch</span></div>
        <div class="stat"><strong>2-Yr</strong><span>Full Warranty</span></div>
      </div>
    </div>
  </section>

  <section class="trust-bar">
    <div>&#x1F69A; Free Express Shipping over $99</div>
    <div>&#x1F6E1; 2-Year Official Warranty</div>
    <div>&#x21BA; 30-Day Hassle-Free Returns</div>
    <div>&#x1F512; 256-Bit Encrypted Checkout</div>
  </section>

  <main id="catalog" class="container">
    <div class="catalog-head">
      <div>
        <h2 id="catalogTitle">Featured Products</h2>
        <p id="catalogSub" class="muted">Showing all curated products</p>
      </div>
      <div class="catalog-controls">
        <select id="categoryFilter" aria-label="Filter by category"><option value="all">All Categories</option></select>
        <select id="sortSelect" aria-label="Sort products">
          <option value="featured">Sort: Featured</option>
          <option value="price-asc">Price: Low to High</option>
          <option value="price-desc">Price: High to Low</option>
          <option value="rating">Top Rated</option>
        </select>
      </div>
    </div>
    <div id="categoryPills" class="pills"></div>
    <section id="productGrid" class="grid"></section>
  </main>

  <section class="newsletter">
    <div class="newsletter-inner">
      <div>
        <h3>Get 10% Off Your First Order</h3>
        <p class="muted">Join 25,000+ subscribers for early access to drops and exclusive deals.</p>
      </div>
      <form id="newsletterForm" class="newsletter-form">
        <input id="newsletterEmail" type="email" required placeholder="Enter your email address..." />
        <button type="submit" class="primary-btn">Subscribe</button>
      </form>
    </div>
  </section>

  <footer id="footer" class="footer">
    <div class="footer-grid">
      <div>
        <h4>{{title}}</h4>
        <p class="muted">Modern direct-to-consumer storefront designed &amp; verified by VAANI Autonomous Dev Engine.</p>
      </div>
      <div>
        <h5>Shop</h5>
        <a href="#catalog" data-nav="audio">Audio &amp; Hi-Fi</a>
        <a href="#catalog" data-nav="workspace">Workspace Gear</a>
        <a href="#catalog" data-nav="wearables">Wearables</a>
        <a href="#catalog" data-nav="smart-home">Smart Home</a>
      </div>
      <div>
        <h5>Customer Care</h5>
        <a href="#footer">Shipping &amp; Delivery</a>
        <a href="#footer">Returns &amp; Warranty</a>
        <a href="#footer">Order Tracking</a>
        <a href="#footer">24/7 Live Support</a>
      </div>
      <div>
        <h5>Promo Code</h5>
        <p class="muted">Apply <code>VAANI10</code> inside your cart drawer for instant 10% savings.</p>
      </div>
    </div>
    <div class="footer-bottom">&copy; 2026 {{title}}. All rights reserved.</div>
  </footer>

  <!-- Slide-Over Cart Drawer -->
  <div id="backdrop" class="backdrop" hidden></div>
  <aside id="cartPanel" class="drawer" hidden>
    <div class="drawer-head">
      <h3>Your Shopping Cart</h3>
      <button id="closeCartBtn" class="ghost-btn" type="button">&times;</button>
    </div>
    <div id="cartList" class="cart-list"></div>
    <div class="promo-row">
      <input id="promoInput" type="text" placeholder="Promo code (try VAANI10)" />
      <button id="applyPromoBtn" class="ghost-btn" type="button">Apply</button>
    </div>
    <div id="promoMsg" class="promo-msg"></div>
    <div class="cart-summary">
      <div><span>Subtotal</span><strong id="cartSubtotal">$0.00</strong></div>
      <div><span>Discount</span><strong id="cartDiscount">-$0.00</strong></div>
      <div><span>Shipping</span><strong id="cartShipping">Free</strong></div>
      <div class="grand"><span>Total</span><strong id="cartTotal">$0.00</strong></div>
    </div>
    <button id="checkoutBtn" class="primary-btn full" type="button">Proceed to Checkout</button>
  </aside>

  <!-- Quick View / Checkout / Wishlist / Orders Modal -->
  <div id="modal" class="modal" hidden>
    <div class="modal-card">
      <button id="closeModalBtn" class="ghost-btn modal-close" type="button">&times;</button>
      <div id="modalBody"></div>
    </div>
  </div>

  <div id="toast" class="toast" hidden></div>

  <script src="products-data.js"></script>
  <script src="app.js"></script>
</body>
</html>
""";

        var css = """
:root {
  --bg: #070b14; --surface: #101726; --surface-2: #172136; --border: rgba(148, 163, 184, 0.16);
  --text: #f1f5f9; --muted: #94a3b8; --accent: #38bdf8; --accent-2: #34d399; --danger: #fb7185;
}
* { box-sizing: border-box; }
html { scroll-behavior: smooth; }
body { margin: 0; font-family: 'Segoe UI', system-ui, -apple-system, sans-serif; background: radial-gradient(circle at top right, #12213d 0%, var(--bg) 45%); color: var(--text); }
a { color: inherit; text-decoration: none; }
.muted { color: var(--muted); }
.navbar { position: sticky; top: 0; z-index: 40; backdrop-filter: blur(16px); background: rgba(7, 11, 20, 0.84); border-bottom: 1px solid var(--border); }
.nav-inner { max-width: 1280px; margin: 0 auto; padding: 0.85rem 1.25rem; display: flex; align-items: center; gap: 1rem; flex-wrap: wrap; }
.brand { font-size: 1.15rem; font-weight: 800; letter-spacing: 0.04em; display: flex; align-items: center; gap: 0.55rem; }
.brand-dot { width: 11px; height: 11px; border-radius: 50%; background: linear-gradient(135deg, var(--accent), var(--accent-2)); box-shadow: 0 0 14px var(--accent); }
.nav-links { display: flex; gap: 0.25rem; margin-left: 0.5rem; flex-wrap: wrap; }
.nav-links a { padding: 0.45rem 0.75rem; border-radius: 8px; font-size: 0.9rem; color: var(--muted); transition: 0.18s; }
.nav-links a:hover, .nav-links a.active { color: var(--text); background: rgba(56, 189, 248, 0.14); }
.nav-actions { display: flex; align-items: center; gap: 0.5rem; margin-left: auto; flex-wrap: wrap; }
input, select { padding: 0.55rem 0.85rem; border-radius: 9px; border: 1px solid var(--border); background: var(--surface-2); color: var(--text); outline: none; font-size: 0.9rem; }
input:focus, select:focus { border-color: var(--accent); }
.primary-btn { padding: 0.6rem 1.05rem; border-radius: 9px; border: none; background: linear-gradient(135deg, #38bdf8, #34d399); color: #051320; font-weight: 700; cursor: pointer; display: inline-flex; align-items: center; justify-content: center; gap: 0.4rem; transition: transform 0.15s, box-shadow 0.15s; }
.primary-btn:hover { transform: translateY(-1px); box-shadow: 0 8px 24px rgba(56, 189, 248, 0.32); }
.primary-btn.full { width: 100%; padding: 0.8rem; font-size: 0.95rem; }
.ghost-btn { padding: 0.55rem 0.85rem; border-radius: 9px; border: 1px solid var(--border); background: rgba(255,255,255,0.04); color: var(--text); font-weight: 600; cursor: pointer; transition: 0.15s; }
.ghost-btn:hover { border-color: rgba(56,189,248,0.5); background: rgba(56,189,248,0.12); }
.hero { max-width: 1280px; margin: 1.5rem auto 0; padding: 0 1.25rem; }
.hero-inner { display: grid; grid-template-columns: 1.45fr 1fr; gap: 2rem; padding: 2.6rem 2.4rem; border-radius: 20px; border: 1px solid rgba(56,189,248,0.24); background: linear-gradient(135deg, rgba(18,38,72,0.92), rgba(14,22,42,0.92)); box-shadow: 0 24px 60px rgba(0,0,0,0.45); align-items: center; }
.hero-pill { display: inline-block; font-size: 0.72rem; font-weight: 700; letter-spacing: 0.08em; padding: 0.32rem 0.75rem; border-radius: 99px; background: rgba(52,211,153,0.16); color: #6ee7b7; border: 1px solid rgba(52,211,153,0.35); margin-bottom: 0.9rem; }
.hero h1 { margin: 0 0 0.8rem; font-size: clamp(1.75rem, 3.1vw, 2.65rem); line-height: 1.15; }
.hero p { margin: 0 0 1.4rem; color: var(--muted); max-width: 560px; line-height: 1.55; }
.hero-ctas { display: flex; gap: 0.75rem; flex-wrap: wrap; }
.hero-stats { display: grid; grid-template-columns: repeat(2, 1fr); gap: 0.9rem; }
.stat { padding: 1.2rem; border-radius: 14px; background: rgba(7,11,20,0.55); border: 1px solid var(--border); text-align: center; }
.stat strong { display: block; font-size: 1.55rem; color: var(--accent); }
.stat span { font-size: 0.8rem; color: var(--muted); }
.trust-bar { max-width: 1280px; margin: 1.25rem auto 0; padding: 0.9rem 1.25rem; display: grid; grid-template-columns: repeat(4, 1fr); gap: 0.8rem; text-align: center; font-size: 0.85rem; color: #cbd5e1; }
.trust-bar > div { padding: 0.7rem; border-radius: 11px; background: rgba(16,23,38,0.75); border: 1px solid var(--border); }
.container { max-width: 1280px; margin: 2rem auto; padding: 0 1.25rem; }
.catalog-head { display: flex; justify-content: space-between; align-items: flex-end; gap: 1rem; flex-wrap: wrap; margin-bottom: 1rem; }
.catalog-head h2 { margin: 0; font-size: 1.5rem; }
.catalog-controls { display: flex; gap: 0.6rem; flex-wrap: wrap; }
.pills { display: flex; gap: 0.5rem; flex-wrap: wrap; margin-bottom: 1.35rem; }
.pill { padding: 0.45rem 0.95rem; border-radius: 99px; border: 1px solid var(--border); background: var(--surface); color: var(--muted); cursor: pointer; font-size: 0.85rem; font-weight: 600; text-transform: capitalize; }
.pill.active, .pill:hover { background: rgba(56,189,248,0.18); border-color: var(--accent); color: var(--text); }
.grid { display: grid; grid-template-columns: repeat(auto-fill, minmax(275px, 1fr)); gap: 1.25rem; }
.card { background: var(--surface); border: 1px solid var(--border); border-radius: 16px; overflow: hidden; display: flex; flex-direction: column; transition: transform 0.2s, border-color 0.2s; }
.card:hover { transform: translateY(-4px); border-color: rgba(56,189,248,0.45); }
.card-visual { position: relative; height: 185px; display: flex; align-items: center; justify-content: center; overflow: hidden; }
.card-visual img { width: 100%; height: 100%; object-fit: cover; }
.card-badge { position: absolute; top: 12px; left: 12px; font-size: 0.72rem; font-weight: 700; padding: 0.24rem 0.6rem; border-radius: 99px; background: rgba(7,11,20,0.78); border: 1px solid rgba(255,255,255,0.2); color: #e2e8f0; }
.wish-btn { position: absolute; top: 10px; right: 10px; width: 34px; height: 34px; border-radius: 50%; border: 1px solid rgba(255,255,255,0.2); background: rgba(7,11,20,0.72); color: #fff; cursor: pointer; font-size: 1rem; }
.wish-btn.on { color: var(--danger); border-color: var(--danger); }
.card-body { padding: 1.1rem; display: flex; flex-direction: column; gap: 0.45rem; flex: 1; }
.card-cat { font-size: 0.74rem; text-transform: uppercase; letter-spacing: 0.08em; color: var(--accent); font-weight: 700; }
.card h3 { margin: 0; font-size: 1.05rem; }
.card-desc { margin: 0; font-size: 0.86rem; color: var(--muted); line-height: 1.45; }
.rating { font-size: 0.82rem; color: #fbbf24; }
.price-row { display: flex; align-items: baseline; gap: 0.55rem; margin-top: auto; padding-top: 0.4rem; }
.price { color: var(--accent-2); font-weight: 800; font-size: 1.2rem; }
.old-price { color: var(--muted); text-decoration: line-through; font-size: 0.88rem; }
.card-actions { display: grid; grid-template-columns: 1fr auto; gap: 0.5rem; margin-top: 0.6rem; }
.newsletter { max-width: 1280px; margin: 3rem auto 0; padding: 0 1.25rem; }
.newsletter-inner { display: flex; justify-content: space-between; align-items: center; gap: 1.5rem; flex-wrap: wrap; padding: 1.8rem 2rem; border-radius: 18px; background: linear-gradient(135deg, rgba(16,35,64,0.9), rgba(16,23,38,0.95)); border: 1px solid var(--border); }
.newsletter-form { display: flex; gap: 0.6rem; flex-wrap: wrap; }
.footer { margin-top: 3rem; border-top: 1px solid var(--border); background: rgba(7,11,20,0.92); padding: 2.5rem 1.25rem 1.5rem; }
.footer-grid { max-width: 1280px; margin: 0 auto; display: grid; grid-template-columns: repeat(4, 1fr); gap: 1.8rem; }
.footer h4, .footer h5 { margin: 0 0 0.7rem; }
.footer a { display: block; font-size: 0.88rem; color: var(--muted); margin-bottom: 0.45rem; }
.footer a:hover { color: var(--accent); }
.footer-bottom { max-width: 1280px; margin: 1.8rem auto 0; padding-top: 1.1rem; border-top: 1px solid var(--border); text-align: center; font-size: 0.82rem; color: var(--muted); }
.backdrop { position: fixed; inset: 0; background: rgba(2,6,14,0.72); backdrop-filter: blur(6px); z-index: 60; }
.drawer { position: fixed; top: 0; right: 0; width: min(410px, 94vw); height: 100vh; z-index: 70; background: var(--surface); border-left: 1px solid var(--border); padding: 1.35rem; display: flex; flex-direction: column; gap: 0.9rem; }
.drawer[hidden], .modal[hidden], .backdrop[hidden], .toast[hidden] { display: none !important; }
.drawer-head { display: flex; justify-content: space-between; align-items: center; }
.cart-list { flex: 1; overflow-y: auto; display: flex; flex-direction: column; gap: 0.7rem; }
.cart-item { display: flex; justify-content: space-between; align-items: center; gap: 0.75rem; padding: 0.75rem; border-radius: 11px; background: var(--surface-2); border: 1px solid var(--border); }
.qty-row { display: flex; align-items: center; gap: 0.4rem; }
.qty-row button { width: 26px; height: 26px; border-radius: 6px; border: 1px solid var(--border); background: var(--surface); color: var(--text); cursor: pointer; }
.promo-row { display: flex; gap: 0.5rem; }
.promo-row input { flex: 1; }
.promo-msg { font-size: 0.8rem; color: var(--accent-2); min-height: 1rem; }
.cart-summary { border-top: 1px solid var(--border); padding-top: 0.8rem; display: flex; flex-direction: column; gap: 0.4rem; font-size: 0.9rem; }
.cart-summary > div { display: flex; justify-content: space-between; }
.cart-summary .grand { font-size: 1.1rem; padding-top: 0.45rem; border-top: 1px solid var(--border); color: var(--accent-2); }
.modal { position: fixed; inset: 0; z-index: 80; display: grid; place-items: center; padding: 1rem; background: rgba(2,6,14,0.75); backdrop-filter: blur(8px); }
.modal-card { position: relative; width: min(620px, 95vw); max-height: 88vh; overflow-y: auto; padding: 1.6rem; border-radius: 18px; background: var(--surface); border: 1px solid rgba(56,189,248,0.3); }
.modal-close { position: absolute; top: 14px; right: 14px; }
.form-stack { display: flex; flex-direction: column; gap: 0.75rem; margin-top: 0.8rem; }
.toast { position: fixed; right: 20px; bottom: 20px; z-index: 90; padding: 0.8rem 1.15rem; border-radius: 11px; background: rgba(16,35,64,0.96); border: 1px solid rgba(56,189,248,0.45); color: #e0f2fe; font-size: 0.88rem; box-shadow: 0 12px 30px rgba(0,0,0,0.45); }
@media (max-width: 900px) {
  .hero-inner, .trust-bar, .footer-grid { grid-template-columns: 1fr; }
}
""";

        var dataJs = $"window.VAANI_PRODUCTS = {productsPayload};\n";
        var appJs = """
const CART_KEY = 'vaani_store_cart_v2';
const WISH_KEY = 'vaani_store_wish_v2';
const ORD_KEY = 'vaani_store_orders_v2';

const rawSource = Array.isArray(window.VAANI_PRODUCTS)
  ? window.VAANI_PRODUCTS
  : (Array.isArray(window.VAANI_PRODUCTS?.products) ? window.VAANI_PRODUCTS.products : []);

const state = {
  products: rawSource.map((p, idx) => ({
    id: Number(p.id || idx + 1),
    title: p.title || 'Featured Item',
    category: (p.category || 'featured').toLowerCase(),
    price: Number(p.price || 99),
    oldPrice: Number(p.oldPrice || (Number(p.price || 99) * 1.25)),
    rating: Number(p.rating || 4.8),
    reviews: Number(p.reviews || 120 + idx * 19),
    badge: p.badge || (idx % 3 === 0 ? 'Bestseller' : 'Featured'),
    accent: p.accent || ['#38bdf8', '#a78bfa', '#34d399', '#f472b6', '#fbbf24'][idx % 5],
    thumbnail: p.thumbnail || '',
    description: p.description || 'Crafted for modern daily performance.'
  })),
  cart: JSON.parse(localStorage.getItem(CART_KEY) || '[]'),
  wishlist: JSON.parse(localStorage.getItem(WISH_KEY) || '[]'),
  orders: JSON.parse(localStorage.getItem(ORD_KEY) || '[]'),
  search: '',
  category: 'all',
  sort: 'featured',
  promoRate: 0
};

function persist() {
  localStorage.setItem(CART_KEY, JSON.stringify(state.cart));
  localStorage.setItem(WISH_KEY, JSON.stringify(state.wishlist));
  localStorage.setItem(ORD_KEY, JSON.stringify(state.orders));
}

function showToast(msg) {
  const el = document.getElementById('toast');
  el.textContent = msg;
  el.hidden = false;
  clearTimeout(showToast._t);
  showToast._t = setTimeout(() => { el.hidden = true; }, 2600);
}

function productArt(p) {
  if (p.thumbnail) {
    return `<img src="${p.thumbnail}" alt="${p.title}" loading="lazy" />`;
  }
  return `<svg width="96" height="96" viewBox="0 0 96 96" aria-hidden="true">
    <defs><linearGradient id="g${p.id}" x1="0" y1="0" x2="1" y2="1"><stop offset="0%" stop-color="${p.accent}"/><stop offset="100%" stop-color="#34d399"/></linearGradient></defs>
    <rect x="14" y="14" width="68" height="68" rx="18" fill="url(#g${p.id})" opacity="0.22"/>
    <circle cx="48" cy="48" r="24" fill="none" stroke="url(#g${p.id})" stroke-width="3"/>
    <circle cx="48" cy="48" r="9" fill="${p.accent}"/>
  </svg>`;
}

function renderPills() {
  const cats = ['all', 'deals', ...new Set(state.products.map(p => p.category))];
  document.getElementById('categoryPills').innerHTML = cats.map(c =>
    `<button type="button" class="pill ${state.category === c ? 'active' : ''}" data-cat="${c}">${c === 'deals' ? 'Flash Deals' : c}</button>`
  ).join('');
}

function renderCatalog() {
  const q = state.search.trim().toLowerCase();
  let list = state.products.filter(p => {
    const catOk = state.category === 'all' ||
      (state.category === 'deals' ? p.oldPrice > p.price : p.category === state.category);
    const qOk = !q || p.title.toLowerCase().includes(q) || p.description.toLowerCase().includes(q) || p.category.includes(q);
    return catOk && qOk;
  });

  if (state.sort === 'price-asc') list.sort((a, b) => a.price - b.price);
  else if (state.sort === 'price-desc') list.sort((a, b) => b.price - a.price);
  else if (state.sort === 'rating') list.sort((a, b) => b.rating - a.rating);

  document.getElementById('catalogSub').textContent = `Showing ${list.length} of ${state.products.length} products`;
  document.getElementById('productGrid').innerHTML = list.map(p => {
    const wished = state.wishlist.includes(p.id);
    return `
      <article class="card">
        <div class="card-visual" style="background:radial-gradient(circle at 30% 25%, ${p.accent}33, #0c1424 72%)">
          ${productArt(p)}
          <span class="card-badge">${p.badge}</span>
          <button type="button" class="wish-btn ${wished ? 'on' : ''}" data-wish="${p.id}" title="Toggle Wishlist">${wished ? '&#9829;' : '&#9825;'}</button>
        </div>
        <div class="card-body">
          <span class="card-cat">${p.category}</span>
          <h3>${p.title}</h3>
          <p class="card-desc">${p.description}</p>
          <div class="rating">&#9733; ${p.rating.toFixed(1)} <span class="muted">(${p.reviews} reviews)</span></div>
          <div class="price-row">
            <span class="price">$${p.price.toFixed(2)}</span>
            <span class="old-price">$${p.oldPrice.toFixed(2)}</span>
          </div>
          <div class="card-actions">
            <button type="button" class="primary-btn" data-add="${p.id}">Add to Cart</button>
            <button type="button" class="ghost-btn" data-view="${p.id}">Quick View</button>
          </div>
        </div>
      </article>`;
  }).join('') || '<p class="muted">No products match your search.</p>';
}

function renderCart() {
  const count = state.cart.reduce((s, i) => s + i.qty, 0);
  document.getElementById('cartCount').textContent = String(count);
  document.getElementById('wishlistCount').textContent = String(state.wishlist.length);
  document.getElementById('ordersCount').textContent = String(state.orders.length);

  let subtotal = 0;
  document.getElementById('cartList').innerHTML = state.cart.map(item => {
    const p = state.products.find(x => x.id === item.id);
    if (!p) return '';
    subtotal += p.price * item.qty;
    return `
      <div class="cart-item">
        <div>
          <strong>${p.title}</strong>
          <div class="muted">$${p.price.toFixed(2)} each</div>
        </div>
        <div class="qty-row">
          <button type="button" data-qty="${p.id}" data-delta="-1">-</button>
          <span>${item.qty}</span>
          <button type="button" data-qty="${p.id}" data-delta="1">+</button>
        </div>
      </div>`;
  }).join('') || '<p class="muted">Your cart is empty. Add a product to begin!</p>';

  const discount = subtotal * state.promoRate;
  const shipping = subtotal > 99 || subtotal === 0 ? 0 : 9.99;
  const total = Math.max(0, subtotal - discount + shipping);
  document.getElementById('cartSubtotal').textContent = `$${subtotal.toFixed(2)}`;
  document.getElementById('cartDiscount').textContent = `-$${discount.toFixed(2)}`;
  document.getElementById('cartShipping').textContent = shipping === 0 ? 'Free' : `$${shipping.toFixed(2)}`;
  document.getElementById('cartTotal').textContent = `$${total.toFixed(2)}`;
}

function openModal(html) {
  document.getElementById('modalBody').innerHTML = html;
  document.getElementById('modal').hidden = false;
}

function closeModal() {
  document.getElementById('modal').hidden = true;
}

function openCart(show) {
  document.getElementById('cartPanel').hidden = !show;
  document.getElementById('backdrop').hidden = !show;
}

function addToCart(id) {
  const existing = state.cart.find(x => x.id === id);
  if (existing) existing.qty += 1; else state.cart.push({ id, qty: 1 });
  persist();
  renderCart();
  const p = state.products.find(x => x.id === id);
  showToast(`Added "${p?.title || 'Item'}" to cart`);
}

function initStorefront() {
  const catSel = document.getElementById('categoryFilter');
  [...new Set(state.products.map(p => p.category))].sort().forEach(c => {
    const opt = document.createElement('option');
    opt.value = c;
    opt.textContent = c.charAt(0).toUpperCase() + c.slice(1);
    catSel.appendChild(opt);
  });

  document.getElementById('searchInput').addEventListener('input', e => { state.search = e.target.value; renderCatalog(); });
  catSel.addEventListener('change', e => { state.category = e.target.value; renderPills(); renderCatalog(); });
  document.getElementById('sortSelect').addEventListener('change', e => { state.sort = e.target.value; renderCatalog(); });

  document.getElementById('categoryPills').addEventListener('click', e => {
    const btn = e.target.closest('[data-cat]');
    if (!btn) return;
    state.category = btn.dataset.cat;
    renderPills();
    renderCatalog();
  });

  document.querySelectorAll('[data-nav]').forEach(a => {
    a.addEventListener('click', () => {
      state.category = a.dataset.nav;
      renderPills();
      renderCatalog();
    });
  });

  document.getElementById('heroDealsBtn').addEventListener('click', () => {
    state.category = 'deals';
    renderPills();
    renderCatalog();
    document.getElementById('catalog').scrollIntoView({ behavior: 'smooth' });
  });

  document.getElementById('productGrid').addEventListener('click', e => {
    const addBtn = e.target.closest('[data-add]');
    if (addBtn) { addToCart(Number(addBtn.dataset.add)); return; }
    const wishBtn = e.target.closest('[data-wish]');
    if (wishBtn) {
      const id = Number(wishBtn.dataset.wish);
      const i = state.wishlist.indexOf(id);
      if (i >= 0) state.wishlist.splice(i, 1); else state.wishlist.push(id);
      persist();
      renderCatalog();
      renderCart();
      return;
    }
    const viewBtn = e.target.closest('[data-view]');
    if (viewBtn) {
      const p = state.products.find(x => x.id === Number(viewBtn.dataset.view));
      if (!p) return;
      openModal(`
        <span class="card-cat">${p.category}</span>
        <h2 style="margin:6px 0 8px">${p.title}</h2>
        <div class="rating">&#9733; ${p.rating.toFixed(1)} (${p.reviews} verified reviews)</div>
        <p class="muted" style="line-height:1.55">${p.description}</p>
        <div class="price-row" style="margin:12px 0"><span class="price">$${p.price.toFixed(2)}</span><span class="old-price">$${p.oldPrice.toFixed(2)}</span></div>
        <button type="button" class="primary-btn full" onclick="window.__vaaniAdd(${p.id})">Add to Cart</button>
      `);
    }
  });
  window.__vaaniAdd = (id) => { addToCart(id); closeModal(); };

  document.getElementById('cartList').addEventListener('click', e => {
    const b = e.target.closest('[data-qty]');
    if (!b) return;
    const id = Number(b.dataset.qty);
    const delta = Number(b.dataset.delta);
    const item = state.cart.find(x => x.id === id);
    if (!item) return;
    item.qty += delta;
    if (item.qty <= 0) state.cart = state.cart.filter(x => x.id !== id);
    persist();
    renderCart();
  });

  document.getElementById('applyPromoBtn').addEventListener('click', () => {
    const code = document.getElementById('promoInput').value.trim().toUpperCase();
    if (code === 'VAANI10') {
      state.promoRate = 0.10;
      document.getElementById('promoMsg').textContent = 'Applied VAANI10 — 10% discount active!';
    } else {
      state.promoRate = 0;
      document.getElementById('promoMsg').textContent = 'Try promo code VAANI10 for 10% off.';
    }
    renderCart();
  });

  document.getElementById('cartBtn').addEventListener('click', () => openCart(true));
  document.getElementById('closeCartBtn').addEventListener('click', () => openCart(false));
  document.getElementById('backdrop').addEventListener('click', () => openCart(false));
  document.getElementById('closeModalBtn').addEventListener('click', closeModal);

  document.getElementById('wishlistNavBtn').addEventListener('click', () => {
    const items = state.products.filter(p => state.wishlist.includes(p.id));
    openModal(`<h2>Your Wishlist (${items.length})</h2>` + (items.length
      ? items.map(p => `<div class="cart-item" style="margin-top:8px"><div><strong>${p.title}</strong><div class="muted">$${p.price.toFixed(2)}</div></div><button class="primary-btn" onclick="window.__vaaniAdd(${p.id})">Add</button></div>`).join('')
      : '<p class="muted">No saved items yet. Click the heart icon on any product.</p>'));
  });

  document.getElementById('ordersNavBtn').addEventListener('click', () => {
    openModal(`<h2>Order History (${state.orders.length})</h2>` + (state.orders.length
      ? state.orders.map(o => `<div class="cart-item" style="margin-top:8px"><div><strong>Order #${o.id}</strong><div class="muted">${o.date} &middot; ${o.items} item(s) &middot; ${o.name}</div></div><strong class="price">${o.total}</strong></div>`).join('')
      : '<p class="muted">No orders placed yet.</p>'));
  });

  document.getElementById('checkoutBtn').addEventListener('click', () => {
    if (state.cart.length === 0) { showToast('Add at least one item before checkout.'); return; }
    openCart(false);
    openModal(`
      <h2>Secure Checkout</h2>
      <p class="muted">Order Total: <strong class="price">${document.getElementById('cartTotal').textContent}</strong></p>
      <form id="checkoutForm" class="form-stack">
        <input id="chkName" required placeholder="Full Name" />
        <input id="chkEmail" type="email" required placeholder="Email Address" />
        <input id="chkAddr" required placeholder="Shipping Address & City" />
        <select id="chkPay"><option>Credit / Debit Card</option><option>UPI / Instant Pay</option><option>Cash on Delivery</option></select>
        <button type="submit" class="primary-btn full">Place Order Now</button>
      </form>
    `);
    document.getElementById('checkoutForm').addEventListener('submit', ev => {
      ev.preventDefault();
      const order = {
        id: 'ORD-' + Math.floor(100000 + Math.random() * 900000),
        name: document.getElementById('chkName').value.trim(),
        items: state.cart.reduce((s, i) => s + i.qty, 0),
        total: document.getElementById('cartTotal').textContent,
        date: new Date().toLocaleDateString()
      };
      state.orders.unshift(order);
      state.cart = [];
      state.promoRate = 0;
      persist();
      renderCart();
      openModal(`<h2>Order Confirmed!</h2><p>Thank you, <strong>${order.name}</strong>! Your order <code>${order.id}</code> (${order.total}) has been placed.</p>`);
    });
  });

  document.getElementById('newsletterForm').addEventListener('submit', e => {
    e.preventDefault();
    document.getElementById('newsletterEmail').value = '';
    showToast('Subscribed! Use promo code VAANI10 at checkout.');
  });

  renderPills();
  renderCatalog();
  renderCart();
}

initStorefront();
""";

        var files = new (string Name, string Content)[]
        {
            ("index.html", html),
            ("styles.css", css),
            ("products-data.js", dataJs),
            ("app.js", appJs)
        };

        var verified = new List<string>();
        foreach (var (name, content) in files)
        {
            var res = await GenerateTemplateDocumentAsync(fullDir, name, content, explicitUserApproved: true, ct, secondaryPin).ConfigureAwait(false);
            if (!res.Succeeded || !res.VerifiedByVoe)
            {
                return new WebScaffoldOutcome(false, fullDir, normalizedType, verified, 0, false, $"Failed writing/verifying '{name}': {res.Evidence}");
            }
            verified.Add(name);
        }

        var scan = ScanAndIndexRepository(fullDir);
        bool syntaxOk = true;
        try
        {
            var check = await Checks.CheckFilesAsync(fullDir, new[] { "index.html", "styles.css", "products-data.js", "app.js" }, ct).ConfigureAwait(false);
            syntaxOk = check.Succeeded;
        }
        catch { syntaxOk = false; }

        await _audit.RecordAsync("coding-agent", "dev.scaffoldWebApp", PermissionTier.Level4Sensitive,
            syntaxOk ? "Completed" : "Warning",
            $"Scaffolded '{normalizedType}' web app in '{fullDir}' ({verified.Count} VOE files, {scan.Symbols.Count} JS symbols, nodeCheck={syntaxOk}).", ct).ConfigureAwait(false);

        return new WebScaffoldOutcome(true, fullDir, normalizedType, verified, scan.Symbols.Count, syntaxOk,
            $"Scaffolded {normalizedType} app with {verified.Count} VOE-verified files.");
    }

    /// <summary>Level-3 gate for launching the user's browser on a generated site (SEC-06).</summary>
    public PermissionDecision AuthorizeBrowserLaunch(string target) =>
        _permissions.Authorize("coding-agent", $"Open '{target}' in the user's browser", PermissionTier.Level3Execute);

    public async Task<ProcessExecutionOutcome> RunBuildOrTestAsync(
        string workingDir,
        string toolName,
        string arguments,
        CancellationToken ct = default)
    {
        var toolDecision = ToolPolicy.Check(toolName);
        if (!toolDecision.Allowed)
        {
            return new ProcessExecutionOutcome(false, -1, $"{toolName} {arguments}", "", toolDecision.Reason, 0, toolDecision);
        }
        toolName = toolDecision.Canonical;

        var decision = _permissions.Authorize("coding-agent", $"Run '{toolName} {arguments}' in '{workingDir}'", PermissionTier.Level3Execute);
        if (!decision.Allowed)
        {
            await _audit.RecordAsync("coding-agent", "dev.buildOrTest", PermissionTier.Level3Execute, "Blocked", decision.Reason, ct).ConfigureAwait(false);
            return new ProcessExecutionOutcome(false, -1, $"{toolName} {arguments}", "", decision.Reason, 0);
        }

        var sw = Stopwatch.StartNew();
        var psi = new ProcessStartInfo
        {
            FileName = toolName,
            Arguments = arguments,
            WorkingDirectory = workingDir,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        Process? proc;
        try { proc = Process.Start(psi); }
        catch (System.ComponentModel.Win32Exception)
        {
            return new ProcessExecutionOutcome(false, -1, $"{toolName} {arguments}", "", $"ToolMissing: '{toolName}' is not installed on this machine (not on PATH).", 0);
        }
        if (proc is null)
            return new ProcessExecutionOutcome(false, -1, $"{toolName} {arguments}", "", "Failed to start process.", 0);
        using var _procGuard = proc;

        var stdoutTask = proc.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = proc.StandardError.ReadToEndAsync(ct);
        try
        {
            await proc.WaitForExitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
            throw;
        }
        sw.Stop();

        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);
        await _audit.RecordAsync("coding-agent", "dev.buildOrTest", PermissionTier.Level3Execute,
            proc.ExitCode == 0 ? "Completed" : "Failed",
            $"{toolName} exited with code {proc.ExitCode} in {sw.ElapsedMilliseconds}ms.", ct).ConfigureAwait(false);

        return new ProcessExecutionOutcome(proc.ExitCode == 0, proc.ExitCode, $"{toolName} {arguments}", stdout, stderr, sw.ElapsedMilliseconds);
    }

    public async Task<ProcessExecutionOutcome> RunSafeGitAsync(string repoRoot, string gitArguments, CancellationToken ct = default)
    {
        // Hard block force-push and destructive git history rewrites
        var lower = (gitArguments ?? string.Empty).ToLowerInvariant();
        if (lower.Contains("--force") || lower.Contains(" -f") || lower.Contains("reset --hard") || lower.Contains("clean -f"))
        {
            const string msg = "Blocked destructive Git operation (--force / reset --hard / clean -f are forbidden).";
            await _audit.RecordAsync("coding-agent", "git.safe", PermissionTier.Level4Sensitive, "Blocked", msg, ct).ConfigureAwait(false);
            return new ProcessExecutionOutcome(false, -1, $"git {gitArguments}", "", msg, 0);
        }

        var decision = _permissions.Authorize("coding-agent", $"git {gitArguments}", PermissionTier.Level3Execute);
        if (!decision.Allowed)
        {
            return new ProcessExecutionOutcome(false, -1, $"git {gitArguments}", "", decision.Reason, 0);
        }

        var sw = Stopwatch.StartNew();
        var psi = new ProcessStartInfo
        {
            FileName = "git",
            Arguments = $"-c safe.directory=\"{repoRoot.Replace('\\', '/')}\" {gitArguments}",
            WorkingDirectory = repoRoot,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        using var proc = Process.Start(psi);
        if (proc is null) return new ProcessExecutionOutcome(false, -1, $"git {gitArguments}", "", "Failed to start git.", 0);

        var stdout = await proc.StandardOutput.ReadToEndAsync(ct).ConfigureAwait(false);
        var stderr = await proc.StandardError.ReadToEndAsync(ct).ConfigureAwait(false);
        await proc.WaitForExitAsync(ct).ConfigureAwait(false);
        sw.Stop();

        return new ProcessExecutionOutcome(proc.ExitCode == 0, proc.ExitCode, $"git {gitArguments}", stdout, stderr, sw.ElapsedMilliseconds);
    }

    public static string GetHonestModelDisclosure(bool isLlmConnected) => isLlmConnected
        ? "LLM runtime connected: full deterministic tooling + neural reasoning/code generation active."
        : "Zero-Model Deterministic Mode: Repository scanning, AST/symbol indexing, dependency graph, error classification, line diffs, template edits (with backup+VOE), builds/tests, and safe Git are active. Open-ended neural code synthesis requires connecting a cloud or local model.";
}
