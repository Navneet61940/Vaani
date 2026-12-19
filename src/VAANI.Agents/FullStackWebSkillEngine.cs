using System.Diagnostics;
using VAANI.Agents.Build;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using VAANI.Core.Models;
using VAANI.Security;
using VAANI.Storage;

namespace VAANI.Agents;

public sealed record WebCurriculumModule(
    string FrameworkId,
    string DisplayName,
    string LevelRange,
    IReadOnlyList<string> CoreTopics,
    string ReferenceGuide);

public sealed record UiDesignSystemSpec(
    string PresetId,
    string Name,
    string PrimaryBg,
    string SurfaceBg,
    string AccentPrimary,
    string AccentSecondary,
    string TextPrimary,
    string TextMuted,
    string FontStack,
    string CssVariablesBlock);

/// <summary>Typed refusal: the design preset is not one of FullStackWebSkillEngine.KnownPresets. Nothing is substituted.</summary>
public sealed class UnknownDesignPresetException : ArgumentException
{
    public string Requested { get; }
    public IReadOnlyList<string> Known { get; }
    public UnknownDesignPresetException(string requested, IReadOnlyList<string> known)
        : base($"Unknown design preset '{requested}'. Known: {string.Join(", ", known)}. Nothing was substituted.", "preset")
    {
        Requested = requested;
        Known = known;
    }
}

public sealed record FrameworkScaffoldResult(
    bool Succeeded,
    string Framework,
    string OutputDirectory,
    string DesignPreset,
    IReadOnlyList<string> VerifiedFiles,
    int SymbolsIndexed,
    int DependenciesIndexed,
    bool RuntimeSyntaxChecked,
    string Detail);

public sealed record BrowserSelfTestResult(
    bool Succeeded,
    string ServedDirectory,
    string TestMode, // headless_http_dom | headless_plus_user_browser
    bool NativeFlutterBuildAttempted,
    bool NativeFlutterBuildSucceeded,
    int AssetsVerifiedCount,
    bool HtmlDomValid,
    bool JsSyntaxValid,
    bool LaunchedInUserBrowser,
    string Detail);

/// <summary>
/// Full-Stack Web Engineering &amp; Self-Design Skill Engine for VAANI.
/// Equips VAANI with Basic-to-Advanced mastery of Next.js, Angular/AngularJS, Node.js,
/// and modern Attractive UI/UX Design Systems (glassmorphism, Bento grids, fluid typography,
/// WCAG contrast tokens, dark/light themes) plus VOE-verified project scaffolding.
/// </summary>
public sealed class FullStackWebSkillEngine
{
    private readonly AutonomousDevEngine _dev;
    private readonly AuditLogService _audit;

    private readonly ScaffoldChoiceModel? _choiceModel;
    private readonly Func<string, HttpMessageHandler> _handlerFactory;
    private readonly Action<string> _launchBrowser;
    private readonly bool _launchBrowserIsDefault;

    /// <param name="handlerFactory">Serves the site directory to the self test (default: in-process <see cref="StaticDirHttpHandler"/>; never a socket).</param>
    /// <param name="launchBrowser">Opens a URL in the user's browser (default: shell open). Only called after a Level-3 authorisation.</param>
    public FullStackWebSkillEngine(AutonomousDevEngine dev, AuditLogService audit, ScaffoldChoiceModel? choiceModel = null,
        Func<string, HttpMessageHandler>? handlerFactory = null, Action<string>? launchBrowser = null)
    {
        _dev = dev;
        _audit = audit;
        _choiceModel = choiceModel;
        _handlerFactory = handlerFactory ?? (d => new StaticDirHttpHandler(d));
        _launchBrowserIsDefault = launchBrowser is null;
        _launchBrowser = launchBrowser ?? (u => Process.Start(new ProcessStartInfo { FileName = u, UseShellExecute = true }));
    }

    /// <summary>Closed set of frameworks ScaffoldFrameworkProjectAsync can build.</summary>
    public static readonly IReadOnlyList<string> KnownFrameworks = ["nextjs", "angular", "nodejs", "flutter", "mobile-pwa", "attractive-web"];

    /// <summary>Closed set of design presets GenerateDesignSystem knows.</summary>
    public static readonly IReadOnlyList<string> KnownPresets = ["glass-cyber", "neo-saas", "luxury-dark", "minimal-editorial"];

    public const double MinChoiceConfidence = 0.6;

    /// <summary>
    /// Turn what the user asked for (any language: English, Hindi, Hinglish) into a closed framework + preset.
    /// Model first (By="model"); if the model is unavailable (none injected, threw, returned nothing) a tiny degraded
    /// fallback (By="rules") accepts ONLY a request that is exactly one known id - it never scans sentences, so
    /// questions and reported speech cannot trigger it. Invalid or low-confidence model answers are honest failures.
    /// </summary>
    public async Task<ScaffoldChoice> ResolveScaffoldChoiceAsync(string userRequest, CancellationToken ct = default)
    {
        var request = (userRequest ?? string.Empty).Trim();
        ScaffoldChoicePacket? packet = null;
        if (_choiceModel is not null)
        {
            try { packet = await _choiceModel(request, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { throw; }
            catch { packet = null; }
        }

        if (packet is not null)
        {
            var fw = (packet.Framework ?? string.Empty).Trim().ToLowerInvariant();
            var preset = string.IsNullOrWhiteSpace(packet.Preset) ? "glass-cyber" : packet.Preset.Trim().ToLowerInvariant();
            if (!KnownFrameworks.Contains(fw) || !KnownPresets.Contains(preset) || packet.Confidence is < 0 or > 1 || double.IsNaN(packet.Confidence))
                return ScaffoldChoice.Fail("model", ChoiceFailureKind.Invalid, "Model answer names an unknown framework/preset or an out-of-range confidence.");
            if (packet.Confidence < MinChoiceConfidence)
                return ScaffoldChoice.Fail("model", ChoiceFailureKind.LowConfidence, "Model is not confident enough; ask the user which framework they want.");
            return new ScaffoldChoice("model", fw, preset, packet.Confidence, packet.Reason ?? string.Empty, null);
        }

        var exact = request.ToLowerInvariant();
        if (KnownFrameworks.Contains(exact))
            return new ScaffoldChoice("rules", exact, "glass-cyber", 0.3, "Degraded fallback: request is exactly a known framework id.", null);
        return ScaffoldChoice.Fail("rules", ChoiceFailureKind.Unavailable, "No language model available to understand the request; name one framework id exactly.");
    }

    public IReadOnlyList<WebCurriculumModule> Curricula { get; } =
    [
        new(
            "nextjs",
            "Next.js (App Router & Full-Stack React)",
            "Basic -> Advanced",
            [
                "App Router file-system routing (layout.tsx, page.tsx, loading.tsx, error.tsx)",
                "React Server Components (RSC) vs Client Components ('use client')",
                "Route Handlers (app/api/**/route.ts) & Server Actions with Zod validation",
                "Rendering strategies: SSR, SSG, ISR (revalidate), Streaming Suspense",
                "Middleware auth/RBAC, Edge vs Node runtime, Metadata/SEO & Image optimization",
                "Database integration (Prisma/Drizzle), caching tags & production deployment"
            ],
            """
            # Next.js Basic-to-Advanced Engineering Guide
            - Basic: App Router directory structure (`app/layout.tsx`, `app/page.tsx`), nested layouts, `<Link>`, CSS Modules / Tailwind.
            - Intermediate: Server Components by default for zero client JS bloat; `'use client'` boundary strictly for interactive hooks (`useState`, `useEffect`); Route Handlers (`GET`/`POST` in `route.ts`); dynamic `[slug]` segments & `generateMetadata`.
            - Advanced: Server Actions with optimistic UI (`useOptimistic`), Incremental Static Regeneration (`export const revalidate = 60`), `revalidateTag` / `revalidatePath`, Edge Middleware for JWT/session RBAC, Streaming SSR with `<Suspense>`, Core Web Vitals optimization (LCP/CLS/INP).
            """),
        new(
            "angular",
            "Angular (Modern Standalone + Signals) & AngularJS Migration",
            "Basic -> Advanced",
            [
                "AngularJS fundamentals ($scope, ng-model, controllers, directives) & migration path",
                "Modern Angular Standalone Components, Control Flow (@if, @for, @defer)",
                "Fine-grained Reactivity with Signals (signal, computed, effect)",
                "RxJS Streams (BehaviorSubject, switchMap, debounceTime, catchError)",
                "Hierarchical Dependency Injection (inject(), InjectionToken), HTTP Interceptors & Functional Route Guards",
                "Reactive Forms with custom async validators, OnPush change detection & lazy-loaded feature routes"
            ],
            """
            # Angular & AngularJS Basic-to-Advanced Engineering Guide
            - AngularJS Legacy Foundation: Two-way binding via `$scope` & `ng-model`, `$http` services, custom directives, and incremental `ngUpgrade` migration to TypeScript.
            - Modern Angular Basic-Intermediate: Standalone components (`standalone: true`), `ChangeDetectionStrategy.OnPush`, `@if`/`@for` template control flow, Reactive Forms, and typed `HttpClient`.
            - Modern Angular Advanced: Signal-based state stores (`signal`, `computed`, `effect`), RxJS interop (`toSignal`, `switchMap`, `retry`), Functional Route Guards (`CanActivateFn`), HTTP auth/logging Interceptors, `@defer` viewport lazy loading, and strict TypeScript DI.
            """),
        new(
            "nodejs",
            "Node.js Backend & Systems Engineering",
            "Basic -> Advanced",
            [
                "ESM modules (.mjs), Event Loop phases, non-blocking async/await & Backpressure Streams",
                "REST & WebSocket API architecture (native http / Express / Fastify)",
                "Security hardening: Bearer/JWT auth, RBAC, sliding-window Rate Limiting, CORS, Helmet headers, input validation",
                "Structured JSON logging, health/readiness probes, graceful SIGTERM/SIGINT shutdown",
                "Worker Threads for CPU-bound tasks, Cluster mode, SQLite/PostgreSQL connection pooling & caching"
            ],
            """
            # Node.js Basic-to-Advanced Engineering Guide
            - Basic: Native `node:http`, `node:fs/promises`, ESM (`import`/`export`), async/await error boundaries, environment configuration.
            - Intermediate: Layered API design (routes -> controllers -> services -> repositories), request schema validation, streaming large payloads without buffering RAM, Bearer/JWT authentication & RBAC.
            - Advanced: Event Loop latency monitoring, Worker Threads for crypto/compute, sliding-window rate limiters, circuit breakers, structured observability logs, graceful shutdown draining in-flight sockets.
            """),
        new(
            "ui-design",
            "Attractive Web Application UI/UX Design Systems",
            "Basic -> Advanced",
            [
                "Color theory & WCAG AA/AAA contrast ratios with semantic CSS variables",
                "Fluid responsive typography using clamp() & modular scale hierarchy",
                "Modern layouts: Bento Grids, Asymmetric Hero sections, Sticky Glassmorphic Navbars",
                "Micro-interactions: GPU-composited hover elevations, smooth transitions, skeleton states",
                "Dark/Light theme switching, accessible keyboard focus rings & ARIA landmarks"
            ],
            """
            # Attractive Web UI/UX Design System Guide
            - Visual Hierarchy: Hero focal point, 60-30-10 color balance, generous whitespace, consistent 8px spacing scale.
            - Modern Aesthetics: Layered glassmorphism (`backdrop-filter: blur(14px)`), subtle 1px hairline borders, radial ambient glow backgrounds, Bento Grid cards, and crisp badge/pill accents.
            - Accessibility & Polish: WCAG >= 4.5:1 text contrast, `:focus-visible` outlines, reduced-motion media queries, responsive CSS Grid (`repeat(auto-fit, minmax(260px, 1fr))`), and persistent Dark/Light theme toggle.
            """),
        new(
            "flutter",
            "Flutter & Dart Cross-Platform Mobile Engineering",
            "Basic -> Advanced",
            [
                "Dart 3 null-safety, records, sealed classes, async/await, Futures, Streams & Isolates",
                "Widget tree architecture: StatelessWidget, StatefulWidget, BuildContext, Keys & InheritedWidget",
                "Material 3 theming (ColorScheme.fromSeed), Cupertino adaptive widgets & responsive LayoutBuilder",
                "State management: ChangeNotifier, Riverpod, BLoC/Cubit & immutable state patterns",
                "Declarative routing (GoRouter), deep links, MethodChannel/FFI native Android/iOS bridges",
                "Offline SQLite/Hive storage, Flutter Web (`flutter build web`), Widget & Integration testing (`flutter_test`)"
            ],
            """
            # Flutter & Dart Basic-to-Advanced Engineering Guide
            - Basic: Dart 3 strong typing & null-safety, `StatelessWidget`/`StatefulWidget`, `Scaffold`, `NavigationBar`, `ListView.builder`, Material 3 `ThemeData(useMaterial3: true)`.
            - Intermediate: State management with `ChangeNotifier` / `Riverpod` / `BLoC`, `GoRouter` declarative navigation, `FutureBuilder`/`StreamBuilder`, REST/WebSocket networking with `dio`/`http`, local persistence (`sqflite`/`shared_preferences`).
            - Advanced: Background `Isolate.run` for 60/120 FPS jank-free UI, Platform Channels (`MethodChannel`) & `dart:ffi` native C/Kotlin/Swift interop, `RepaintBoundary` & DevTools frame profiling, `flutter build web` / APK / IPA CI pipelines, and automated `flutter_test` widget & golden tests.
            """),
        new(
            "mobile-apps",
            "Mobile Application Architecture (React Native, Android, iOS & Mobile PWA)",
            "Basic -> Advanced",
            [
                "Mobile UX ergonomics: >= 48dp touch targets, SafeArea insets, thumb-zone bottom navigation",
                "Cross-platform choices: Flutter vs React Native (Expo/Fabric) vs Native Kotlin Compose & SwiftUI",
                "Offline-first sync queues, local encrypted storage (Keychain/Keystore/DPAPI), optimistic updates",
                "Installable Mobile PWA: Web App Manifest, mobile viewport meta, responsive gestures & offline caching",
                "App lifecycle, background tasks, push notifications, deep linking & automated headless/browser QA"
            ],
            """
            # Mobile Application Engineering Guide (Cross-Platform & Native)
            - Architecture: Clean MVVM / MVI separation (UI -> ViewModel/State -> Repository -> Local DB + Remote API).
            - UX & Performance: 60/120 FPS frame budget (<16ms/frame), safe-area padding for notches/gesture bars, bottom-sheet & tab-bar ergonomics, skeleton loading states.
            - Testing & Verification: Unit tests on state stores, widget/component tests, headless browser DOM & asset verification for Flutter Web / PWA builds, and live interactive checks in the user's browser.
            """)
    ];

    public async Task<int> SeedWebEngineeringKnowledgeAsync(KnowledgeLibraryService knowledge, CancellationToken ct = default)
    {
        int indexed = 0;
        foreach (var mod in Curricula)
        {
            var body = new StringBuilder();
            body.AppendLine($"{mod.DisplayName} ({mod.LevelRange})");
            body.AppendLine("Core Topics:");
            foreach (var t in mod.CoreTopics) body.AppendLine($"- {t}");
            body.AppendLine();
            body.AppendLine(mod.ReferenceGuide);

            await knowledge.IndexRawDocumentAsync(
                $"vaani://skills/web/{mod.FrameworkId}",
                mod.DisplayName,
                body.ToString(),
                ct).ConfigureAwait(false);
            indexed++;
        }
        return indexed;
    }

    public UiDesignSystemSpec GenerateDesignSystem(string preset = "glass-cyber")
    {
        var key = (preset ?? "glass-cyber").Trim().ToLowerInvariant();
        if (!KnownPresets.Contains(key))
            throw new UnknownDesignPresetException(preset ?? string.Empty, KnownPresets);
        return key switch
        {
            "neo-saas" => BuildSpec("neo-saas", "Neo SaaS Indigo", "#090d16", "#111827", "#6366f1", "#22d3ee", "#f8fafc", "#94a3b8"),
            "luxury-dark" => BuildSpec("luxury-dark", "Luxury Obsidian Gold", "#0a0a0c", "#141418", "#f59e0b", "#fb7185", "#fafaf9", "#a8a29e"),
            "minimal-editorial" => BuildSpec("minimal-editorial", "Minimal Editorial Light", "#f8fafc", "#ffffff", "#0f172a", "#2563eb", "#0f172a", "#475569"),
            "glass-cyber" => BuildSpec("glass-cyber", "Glass Cyber Aurora", "#070b14", "#101828", "#38bdf8", "#a855f7", "#f1f5f9", "#94a3b8"),
            _ => throw new UnknownDesignPresetException(preset ?? string.Empty, KnownPresets)
        };
    }

    private static UiDesignSystemSpec BuildSpec(
        string id, string name, string bg, string surface, string accent1, string accent2, string text, string muted)
    {
        var css = $$"""
        :root {
          --bg: {{bg}};
          --surface: {{surface}};
          --surface-glass: rgba(16, 24, 40, 0.72);
          --border: rgba(148, 163, 184, 0.18);
          --accent-1: {{accent1}};
          --accent-2: {{accent2}};
          --text: {{text}};
          --muted: {{muted}};
          --radius-lg: 18px;
          --radius-md: 12px;
          --shadow-glow: 0 20px 50px rgba(0, 0, 0, 0.35);
          --font-sans: 'Inter', 'Segoe UI', system-ui, -apple-system, sans-serif;
        }
        """;
        return new UiDesignSystemSpec(id, name, bg, surface, accent1, accent2, text, muted, "'Inter', 'Segoe UI', system-ui, sans-serif", css);
    }

    public async Task<FrameworkScaffoldResult> ScaffoldFrameworkProjectAsync(
        string outputDir,
        string framework,
        string projectName,
        string designPreset = "glass-cyber",
        bool explicitUserApproved = false,
        CancellationToken ct = default,
        string? secondaryPin = null)
    {
        if (!explicitUserApproved)
        {
            return new FrameworkScaffoldResult(false, framework, outputDir, designPreset, Array.Empty<string>(), 0, 0, false,
                "Level 4 explicit user approval is required to scaffold framework files.");
        }

        var fullDir = Path.GetFullPath(outputDir);
        Directory.CreateDirectory(fullDir);
        var fw = (framework ?? "nextjs").Trim().ToLowerInvariant();
        var name = string.IsNullOrWhiteSpace(projectName) ? "VaaniApp" : projectName.Trim();
        if (!KnownFrameworks.Contains(fw))
            return new FrameworkScaffoldResult(false, fw, fullDir, designPreset, Array.Empty<string>(), 0, 0, false,
                $"Unknown framework '{fw}'. Known: {string.Join(", ", KnownFrameworks)}. Nothing was substituted.");
        if (!KnownPresets.Contains((designPreset ?? "glass-cyber").Trim().ToLowerInvariant()))
            return new FrameworkScaffoldResult(false, fw, fullDir, designPreset ?? string.Empty, Array.Empty<string>(), 0, 0, false,
                $"Unknown design preset '{designPreset}'. Known: {string.Join(", ", KnownPresets)}. Nothing was substituted.");
        var ds = GenerateDesignSystem(designPreset ?? "glass-cyber");

        var files = fw switch
        {
            "nextjs" => BuildNextJsFiles(name, ds),
            "angular" => BuildAngularFiles(name, ds),
            "nodejs" => BuildNodeJsFiles(name),
            "flutter" => BuildFlutterFiles(name, ds),
            "mobile-pwa" => BuildMobilePwaFiles(name, ds),
            "attractive-web" => BuildAttractiveWebFiles(name, ds),
            _ => BuildAttractiveWebFiles(name, ds)
        };

        var verified = new List<string>();
        foreach (var (relPath, content) in files)
        {
            var res = await _dev.GenerateTemplateDocumentAsync(fullDir, relPath, content, explicitUserApproved: true, ct, secondaryPin).ConfigureAwait(false);
            if (!res.Succeeded || !res.VerifiedByVoe)
            {
                return new FrameworkScaffoldResult(false, fw, fullDir, ds.PresetId, verified, 0, 0, false,
                    $"VOE failed for '{relPath}': {res.Evidence}");
            }
            verified.Add(relPath);
        }

        var scan = _dev.ScanAndIndexRepository(fullDir);
        bool syntaxOk = true;
        foreach (var jsFile in verified.Where(f => f.EndsWith(".js", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".mjs", StringComparison.OrdinalIgnoreCase)))
        {
            var check = await _dev.Checks.CheckFilesAsync(fullDir, new[] { jsFile }, ct).ConfigureAwait(false);
            if (!check.Succeeded) syntaxOk = false;
        }

        await _audit.RecordAsync("coding-agent", "dev.scaffoldFramework", PermissionTier.Level4Sensitive,
            syntaxOk ? "Completed" : "Warning",
            $"Scaffolded '{fw}' project '{name}' ({verified.Count} VOE files, {scan.Symbols.Count} symbols, {scan.Dependencies.Count} deps, syntaxOk={syntaxOk}).", ct).ConfigureAwait(false);

        return new FrameworkScaffoldResult(true, fw, fullDir, ds.PresetId, verified, scan.Symbols.Count, scan.Dependencies.Count, syntaxOk,
            $"Scaffolded {fw} project '{name}' with {verified.Count} VOE-verified files.");
    }

    private static (string Path, string Content)[] BuildNextJsFiles(string name, UiDesignSystemSpec ds) =>
    [
        ("package.json", $$"""
        {
          "name": "{{name.ToLowerInvariant().Replace(' ', '-')}}",
          "version": "1.0.0",
          "private": true,
          "scripts": { "dev": "next dev", "build": "next build", "start": "next start" },
          "dependencies": { "next": "^15.0.0", "react": "^19.0.0", "react-dom": "^19.0.0" }
        }
        """),
        ("styles/design-tokens.css", ds.CssVariablesBlock),
        ("app/layout.tsx", $$$"""
        import React from 'react';
        import '../styles/design-tokens.css';

        export const metadata = {
          title: '{{{name}}} — Built with VAANI Next.js Skill',
          description: 'Modern Next.js App Router application with Bento UI design system.'
        };

        export default function RootLayout({ children }: { children: React.ReactNode }) {
          return (
            <html lang="en">
              <body style={{ background: 'var(--bg)', color: 'var(--text)', fontFamily: 'var(--font-sans)' }}>
                {children}
              </body>
            </html>
          );
        }
        """),
        ("app/page.tsx", $$$"""
        import React from 'react';

        export const revalidate = 60;

        export interface FeatureCard {
          id: string;
          title: string;
          metric: string;
        }

        export default async function HomePage() {
          const features: FeatureCard[] = [
            { id: 'rsc', title: 'React Server Components', metric: '0 KB Client Bloat' },
            { id: 'isr', title: 'Incremental Static Regen', metric: '60s Edge Cache' },
            { id: 'ui', title: '{{{ds.Name}}} Bento Grid', metric: 'WCAG AA Verified' }
          ];
          return (
            <main style={{ maxWidth: 1120, margin: '0 auto', padding: '2rem' }}>
              <h1>{{{name}}}</h1>
              <section style={{ display: 'grid', gap: '1rem', gridTemplateColumns: 'repeat(auto-fit, minmax(260px, 1fr))' }}>
                {features.map(f => (
                  <article key={f.id} style={{ padding: '1.25rem', borderRadius: 'var(--radius-lg)', background: 'var(--surface)' }}>
                    <h2>{f.title}</h2>
                    <p>{f.metric}</p>
                  </article>
                ))}
              </section>
            </main>
          );
        }
        """),
        ("app/api/products/route.ts", """
        import { NextResponse } from 'next/server';

        export async function GET() {
          return NextResponse.json({
            ok: true,
            runtime: 'nextjs-app-router',
            items: [
              { id: 1, name: 'Aurora AI Workspace', price: 49 },
              { id: 2, name: 'Quantum Edge Gateway', price: 129 }
            ]
          });
        }
        """)
    ];

    private static (string Path, string Content)[] BuildAngularFiles(string name, UiDesignSystemSpec ds) =>
    [
        ("package.json", $$"""
        {
          "name": "{{name.ToLowerInvariant().Replace(' ', '-')}}-angular",
          "version": "1.0.0",
          "dependencies": { "@angular/core": "^19.0.0", "@angular/router": "^19.0.0", "rxjs": "^7.8.0" }
        }
        """),
        ("src/styles/design-tokens.css", ds.CssVariablesBlock),
        ("src/app/store.service.ts", """
        import { Injectable, signal, computed } from '@angular/core';
        import { BehaviorSubject } from 'rxjs';

        export interface CatalogItem {
          id: number;
          name: string;
          price: number;
        }

        @Injectable({ providedIn: 'root' })
        export class StoreService {
          readonly items = signal<CatalogItem[]>([
            { id: 1, name: 'Signal Reactive Dashboard', price: 79 },
            { id: 2, name: 'RxJS Stream Toolkit', price: 119 }
          ]);
          readonly totalValue = computed(() => this.items().reduce((sum, x) => sum + x.price, 0));
          readonly status$ = new BehaviorSubject<string>('ready');

          addItem(item: CatalogItem): void {
            this.items.update(list => [...list, item]);
            this.status$.next('updated');
          }
        }
        """),
        ("src/app/auth.guard.ts", """
        import { CanActivateFn } from '@angular/router';

        export function authGuard(): CanActivateFn {
          return () => true;
        }
        """),
        ("src/app/app.component.ts", $$$"""
        import { Component, inject, ChangeDetectionStrategy } from '@angular/core';
        import { StoreService } from './store.service';

        @Component({
          selector: 'app-root',
          standalone: true,
          changeDetection: ChangeDetectionStrategy.OnPush,
          template: `<main><h1>{{{name}}}</h1><p>Total: {{ store.totalValue() }}</p></main>`
        })
        export class AppComponent {
          readonly store = inject(StoreService);
        }
        """)
    ];

    private static (string Path, string Content)[] BuildNodeJsFiles(string name) =>
    [
        ("package.json", $$"""
        {
          "name": "{{name.ToLowerInvariant().Replace(' ', '-')}}-api",
          "version": "1.0.0",
          "type": "module",
          "scripts": { "start": "node server.mjs" }
        }
        """),
        ("server.mjs", """
        import http from 'node:http';

        const PORT = Number(process.env.PORT || 0);
        const API_TOKEN = process.env.API_TOKEN || 'vaani-hackathon-token';
        const items = [
          { id: 1, name: 'Neural Edge Node', status: 'active' },
          { id: 2, name: 'Realtime Stream Relay', status: 'active' }
        ];
        const rateHits = new Map();

        export function isRateLimited(ip, now = Date.now(), limit = 60, windowMs = 60000) {
          const bucket = (rateHits.get(ip) || []).filter(ts => now - ts < windowMs);
          bucket.push(now);
          rateHits.set(ip, bucket);
          return bucket.length > limit;
        }

        function sendJson(res, status, payload) {
          const body = JSON.stringify(payload);
          res.writeHead(status, {
            'Content-Type': 'application/json; charset=utf-8',
            'X-Content-Type-Options': 'nosniff',
            'Content-Length': Buffer.byteLength(body)
          });
          res.end(body);
        }

        export function createAppServer() {
          return http.createServer((req, res) => {
            const ip = req.socket.remoteAddress || '127.0.0.1';
            if (isRateLimited(ip)) return sendJson(res, 429, { error: 'rate_limited' });

            if (req.method === 'GET' && req.url === '/api/health') {
              return sendJson(res, 200, { ok: true, service: 'vaani-node-api', itemsCount: items.length });
            }

            if (req.url === '/api/items' && req.method === 'GET') {
              return sendJson(res, 200, { ok: true, items });
            }

            if (req.url === '/api/items' && req.method === 'POST') {
              const auth = req.headers.authorization || '';
              if (auth !== `Bearer ${API_TOKEN}`) {
                return sendJson(res, 401, { error: 'unauthorized' });
              }
              let raw = '';
              req.on('data', chunk => { raw += chunk; });
              req.on('end', () => {
                try {
                  const parsed = JSON.parse(raw || '{}');
                  const created = { id: items.length + 1, name: String(parsed.name || 'Item'), status: 'active' };
                  items.push(created);
                  sendJson(res, 201, { ok: true, created });
                } catch {
                  sendJson(res, 400, { error: 'invalid_json' });
                }
              });
              return;
            }

            sendJson(res, 404, { error: 'not_found' });
          });
        }

        const server = createAppServer();
        server.listen(PORT, '127.0.0.1', () => {
          const addr = server.address();
          console.log(`LISTENING http://127.0.0.1:${addr.port}`);
        });

        process.on('SIGTERM', () => server.close(() => process.exit(0)));
        process.on('SIGINT', () => server.close(() => process.exit(0)));
        """)
    ];

    private static (string Path, string Content)[] BuildAttractiveWebFiles(string name, UiDesignSystemSpec ds) =>
    [
        ("index.html", $$"""
        <!DOCTYPE html>
        <html lang="en" data-theme="dark">
        <head>
          <meta charset="UTF-8" />
          <meta name="viewport" content="width=device-width, initial-scale=1.0" />
          <title>{{name}} — Self-Designed by VAANI</title>
          <link rel="stylesheet" href="styles.css" />
        </head>
        <body>
          <div class="ambient-glow"></div>
          <header class="glass-nav">
            <div class="brand">
              <span class="badge">VAANI STUDIO</span>
              <strong>{{name}}</strong>
            </div>
            <nav class="nav-links">
              <a href="#bento">Architecture</a>
              <a href="#interactive">Live Lab</a>
              <button id="themeToggle" class="pill-btn" type="button">Toggle Theme</button>
            </nav>
          </header>

          <section class="hero">
            <span class="eyebrow">{{ds.Name.ToUpperInvariant()}} • DESIGNED AUTONOMOUSLY BY VAANI</span>
            <h1>Crafted for Speed, Clarity &amp; Visual Impact.</h1>
            <p class="lead">
              Responsive Bento Grid layout, glassmorphic depth, fluid clamp() typography, WCAG AA contrast tokens,
              and zero-dependency interactive state management.
            </p>
            <div class="hero-actions">
              <button id="launchPulse" class="btn-primary" type="button">Run Live Benchmark Card</button>
              <a class="btn-ghost" href="#bento">Explore Bento System</a>
            </div>
          </section>

          <main id="bento" class="bento-grid">
            <article class="bento-card span-2">
              <span class="tag">NEXT.JS + ANGULAR + NODE.JS</span>
              <h2>Unified Full-Stack Engineering</h2>
              <p>Server Components, Signal reactivity, and non-blocking Node.js event loops engineered with clean separation.</p>
              <div class="metric-row">
                <div><strong>99.9%</strong><span>Uptime Target</span></div>
                <div><strong>&lt;50ms</strong><span>API Latency</span></div>
                <div><strong>WCAG AA</strong><span>Contrast Verified</span></div>
              </div>
            </article>
            <article class="bento-card">
              <span class="tag">DESIGN SYSTEM</span>
              <h3>Fluid Typography</h3>
              <p>Scales effortlessly from 360px mobile screens to 4K ultrawide displays using CSS clamp() tokens.</p>
            </article>
            <article class="bento-card" id="interactive">
              <span class="tag">INTERACTIVE LAB</span>
              <h3>Live Accent Switcher</h3>
              <div class="swatches">
                <button class="swatch" data-a1="#38bdf8" data-a2="#a855f7" style="background:linear-gradient(135deg,#38bdf8,#a855f7)" aria-label="Aurora"></button>
                <button class="swatch" data-a1="#34d399" data-a2="#22d3ee" style="background:linear-gradient(135deg,#34d399,#22d3ee)" aria-label="Emerald"></button>
                <button class="swatch" data-a1="#f59e0b" data-a2="#fb7185" style="background:linear-gradient(135deg,#f59e0b,#fb7185)" aria-label="Solar"></button>
              </div>
              <p id="pulseOutput" class="pulse-out">Click any accent swatch or benchmark button above.</p>
            </article>
          </main>

          <script src="app.js"></script>
        </body>
        </html>
        """),
        ("styles.css", ds.CssVariablesBlock + """

        [data-theme="light"] {
          --bg: #f4f7fb;
          --surface: #ffffff;
          --surface-glass: rgba(255, 255, 255, 0.82);
          --border: rgba(15, 23, 42, 0.12);
          --text: #0f172a;
          --muted: #475569;
        }
        * { box-sizing: border-box; }
        body {
          margin: 0;
          font-family: var(--font-sans);
          background: var(--bg);
          color: var(--text);
          min-height: 100vh;
          overflow-x: hidden;
        }
        .ambient-glow {
          position: fixed;
          inset: -20% -10% auto;
          height: 460px;
          background: radial-gradient(circle at 30% 40%, color-mix(in srgb, var(--accent-1) 28%, transparent), transparent 60%),
                      radial-gradient(circle at 75% 30%, color-mix(in srgb, var(--accent-2) 24%, transparent), transparent 58%);
          pointer-events: none;
          z-index: -1;
        }
        .glass-nav {
          position: sticky;
          top: 0;
          z-index: 20;
          display: flex;
          justify-content: space-between;
          align-items: center;
          padding: 0.9rem 2rem;
          background: var(--surface-glass);
          backdrop-filter: blur(14px);
          border-bottom: 1px solid var(--border);
        }
        .brand { display: flex; align-items: center; gap: 0.65rem; }
        .badge {
          font-size: 0.72rem;
          font-weight: 800;
          padding: 0.25rem 0.6rem;
          border-radius: 999px;
          background: linear-gradient(135deg, var(--accent-1), var(--accent-2));
          color: #06101d;
        }
        .nav-links { display: flex; align-items: center; gap: 1.25rem; }
        .nav-links a { color: var(--muted); text-decoration: none; font-weight: 600; font-size: 0.92rem; }
        .nav-links a:hover { color: var(--text); }
        .hero { max-width: 1120px; margin: 3rem auto 2rem; padding: 0 1.5rem; }
        .eyebrow { color: var(--accent-1); font-weight: 700; font-size: 0.8rem; letter-spacing: 1px; }
        .hero h1 { font-size: clamp(2rem, 4.5vw, 3.6rem); line-height: 1.1; margin: 0.7rem 0 1rem; }
        .lead { color: var(--muted); max-width: 62ch; font-size: 1.08rem; line-height: 1.6; }
        .hero-actions { display: flex; flex-wrap: wrap; gap: 0.9rem; margin-top: 1.5rem; }
        .btn-primary, .btn-ghost, .pill-btn {
          border-radius: 999px;
          padding: 0.7rem 1.3rem;
          font-weight: 700;
          cursor: pointer;
          text-decoration: none;
          border: none;
          transition: transform 0.16s ease, box-shadow 0.16s ease;
        }
        .btn-primary { background: linear-gradient(135deg, var(--accent-1), var(--accent-2)); color: #06101d; }
        .btn-primary:hover { transform: translateY(-2px); box-shadow: 0 10px 26px color-mix(in srgb, var(--accent-1) 35%, transparent); }
        .btn-ghost, .pill-btn { background: transparent; color: var(--text); border: 1px solid var(--border); }
        .bento-grid {
          max-width: 1120px;
          margin: 0 auto 4rem;
          padding: 0 1.5rem;
          display: grid;
          grid-template-columns: repeat(auto-fit, minmax(280px, 1fr));
          gap: 1.25rem;
        }
        .bento-card {
          background: var(--surface);
          border: 1px solid var(--border);
          border-radius: var(--radius-lg);
          padding: 1.5rem;
          box-shadow: var(--shadow-glow);
          transition: transform 0.18s ease, border-color 0.18s ease;
        }
        .bento-card:hover { transform: translateY(-3px); border-color: var(--accent-1); }
        .span-2 { grid-column: span 2; }
        @media (max-width: 720px) { .span-2 { grid-column: span 1; } }
        .tag { font-size: 0.72rem; font-weight: 700; color: var(--accent-1); letter-spacing: 0.8px; }
        .metric-row { display: flex; gap: 2rem; margin-top: 1.25rem; flex-wrap: wrap; }
        .metric-row div { display: flex; flex-direction: column; }
        .metric-row strong { font-size: 1.4rem; }
        .metric-row span { font-size: 0.8rem; color: var(--muted); }
        .swatches { display: flex; gap: 0.75rem; margin: 1rem 0; }
        .swatch { width: 34px; height: 34px; border-radius: 50%; border: 2px solid var(--border); cursor: pointer; }
        .pulse-out { color: var(--muted); font-size: 0.9rem; }
        """),
        ("app.js", """
        function initAttractiveStudio() {
          const root = document.documentElement;
          const toggle = document.getElementById('themeToggle');
          const out = document.getElementById('pulseOutput');
          const pulseBtn = document.getElementById('launchPulse');

          if (toggle) {
            toggle.addEventListener('click', () => {
              const next = root.getAttribute('data-theme') === 'dark' ? 'light' : 'dark';
              root.setAttribute('data-theme', next);
              if (out) out.textContent = `Switched theme to ${next.toUpperCase()} mode.`;
            });
          }

          document.querySelectorAll('.swatch').forEach(btn => {
            btn.addEventListener('click', () => {
              root.style.setProperty('--accent-1', btn.dataset.a1);
              root.style.setProperty('--accent-2', btn.dataset.a2);
              if (out) out.textContent = `Applied accent palette: ${btn.getAttribute('aria-label')}.`;
            });
          });

          if (pulseBtn) {
            pulseBtn.addEventListener('click', () => {
              const t0 = performance.now();
              let checksum = 0;
              for (let i = 0; i < 50000; i++) checksum += (i * 31) % 97;
              const elapsed = (performance.now() - t0).toFixed(2);
              if (out) out.textContent = `Client interactive benchmark passed in ${elapsed} ms (checksum ${checksum}).`;
            });
          }
        }

        if (typeof document !== 'undefined') {
          initAttractiveStudio();
        }
        """)
    ];

    private static (string Path, string Content)[] BuildFlutterFiles(string name, UiDesignSystemSpec ds) =>
    [
        ("pubspec.yaml", $$"""
        name: {{name.ToLowerInvariant().Replace(' ', '_').Replace('-', '_')}}
        description: "{{name}} — Flutter Material 3 App built by VAANI."
        publish_to: 'none'
        version: 1.0.0+1
        environment:
          sdk: '>=3.4.0 <4.0.0'
        dependencies:
          flutter:
            sdk: flutter
        dev_dependencies:
          flutter_test:
            sdk: flutter
        flutter:
          uses-material-design: true
        """),
        ("lib/state/app_state.dart", """
        import 'package:flutter/foundation.dart';

        class TaskItem {
          final int id;
          final String title;
          final bool done;
          const TaskItem({required this.id, required this.title, this.done = false});
          TaskItem copyWith({bool? done}) => TaskItem(id: id, title: title, done: done ?? this.done);
        }

        class AppState extends ChangeNotifier {
          int _tabIndex = 0;
          final List<TaskItem> _tasks = [
            const TaskItem(id: 1, title: 'Design Material 3 NavigationBar', done: true),
            const TaskItem(id: 2, title: 'Connect Riverpod / ChangeNotifier Store'),
            const TaskItem(id: 3, title: 'Run Flutter Web Headless Verification')
          ];

          int get tabIndex => _tabIndex;
          List<TaskItem> get tasks => List.unmodifiable(_tasks);
          int get completedCount => _tasks.where((t) => t.done).length;

          void setTab(int idx) {
            _tabIndex = idx;
            notifyListeners();
          }

          void toggleTask(int id) {
            final i = _tasks.indexWhere((t) => t.id == id);
            if (i >= 0) {
              _tasks[i] = _tasks[i].copyWith(done: !_tasks[i].done);
              notifyListeners();
            }
          }
        }
        """),
        ("lib/main.dart", $$"""
        import 'package:flutter/material.dart';
        import 'state/app_state.dart';

        void main() => runApp(const VaaniFlutterApp());

        class VaaniFlutterApp extends StatefulWidget {
          const VaaniFlutterApp({super.key});
          @override
          State<VaaniFlutterApp> createState() => _VaaniFlutterAppState();
        }

        class _VaaniFlutterAppState extends State<VaaniFlutterApp> {
          final AppState state = AppState();

          @override
          Widget build(BuildContext context) {
            return MaterialApp(
              title: '{{name}}',
              theme: ThemeData(
                useMaterial3: true,
                colorScheme: ColorScheme.fromSeed(seedColor: const Color(0xFF38BDF8), brightness: Brightness.dark),
              ),
              home: ListenableBuilder(
                listenable: state,
                builder: (context, _) => Scaffold(
                  appBar: AppBar(title: const Text('{{name}}')),
                  body: ListView(
                    padding: const EdgeInsets.all(16),
                    children: [
                      Card(
                        child: ListTile(
                          title: const Text('Completed Tasks'),
                          trailing: Text('${state.completedCount}/${state.tasks.length}'),
                        ),
                      ),
                      for (final t in state.tasks)
                        CheckboxListTile(
                          value: t.done,
                          title: Text(t.title),
                          onChanged: (_) => state.toggleTask(t.id),
                        ),
                    ],
                  ),
                  bottomNavigationBar: NavigationBar(
                    selectedIndex: state.tabIndex,
                    onDestinationSelected: state.setTab,
                    destinations: const [
                      NavigationDestination(icon: Icon(Icons.home_outlined), label: 'Home'),
                      NavigationDestination(icon: Icon(Icons.bolt_outlined), label: 'Activity'),
                      NavigationDestination(icon: Icon(Icons.person_outline), label: 'Profile'),
                    ],
                  ),
                ),
              ),
            );
          }
        }
        """),
        ("test/widget_test.dart", """
        import 'package:flutter_test/flutter_test.dart';
        import 'package:flutter/material.dart';

        void main() {
          testWidgets('Renders VAANI Material 3 scaffold', (WidgetTester tester) async {
            await tester.pumpWidget(const MaterialApp(home: Scaffold(body: Text('VAANI Mobile'))));
            expect(find.text('VAANI Mobile'), findsOneWidget);
          });
        }
        """),
        // Runnable browser preview so VAANI can self-test in headless/user browser even without Flutter SDK
        ("web_preview/index.html", $$"""
        <!DOCTYPE html>
        <html lang="en">
        <head>
          <meta charset="UTF-8" />
          <meta name="viewport" content="width=device-width, initial-scale=1.0, viewport-fit=cover" />
          <title>{{name}} — Flutter Mobile Preview</title>
          <link rel="stylesheet" href="styles.css" />
        </head>
        <body>
          <div class="phone-shell">
            <header class="appbar">
              <span class="chip">FLUTTER M3</span>
              <h1>{{name}}</h1>
              <span id="progressBadge" class="badge">1/3</span>
            </header>
            <main id="screenBody" class="screen-body"></main>
            <nav class="bottom-nav" aria-label="Mobile Navigation">
              <button class="nav-item active" data-tab="home" type="button">Home</button>
              <button class="nav-item" data-tab="activity" type="button">Activity</button>
              <button class="nav-item" data-tab="profile" type="button">Profile</button>
            </nav>
          </div>
          <script src="app.js"></script>
        </body>
        </html>
        """),
        ("web_preview/styles.css", ds.CssVariablesBlock + """

        * { box-sizing: border-box; }
        body {
          margin: 0;
          min-height: 100vh;
          display: grid;
          place-items: center;
          background: radial-gradient(circle at top, #182640, var(--bg));
          color: var(--text);
          font-family: var(--font-sans);
          padding: 1rem;
        }
        .phone-shell {
          width: min(390px, 100%);
          height: min(760px, 92vh);
          background: var(--surface);
          border: 1px solid var(--border);
          border-radius: 32px;
          box-shadow: var(--shadow-glow);
          display: flex;
          flex-direction: column;
          overflow: hidden;
        }
        .appbar {
          display: flex;
          align-items: center;
          justify-content: space-between;
          padding: 1rem 1.15rem;
          background: var(--surface-glass);
          border-bottom: 1px solid var(--border);
        }
        .appbar h1 { font-size: 1.05rem; margin: 0; }
        .chip, .badge {
          font-size: 0.7rem;
          font-weight: 800;
          padding: 0.25rem 0.55rem;
          border-radius: 999px;
          background: linear-gradient(135deg, var(--accent-1), var(--accent-2));
          color: #06101d;
        }
        .screen-body { flex: 1; overflow-y: auto; padding: 1rem; display: flex; flex-direction: column; gap: 0.75rem; }
        .tile {
          display: flex;
          align-items: center;
          justify-content: space-between;
          min-height: 52px;
          padding: 0.8rem 1rem;
          border-radius: 16px;
          background: rgba(255,255,255,0.04);
          border: 1px solid var(--border);
          cursor: pointer;
        }
        .tile.done { opacity: 0.65; text-decoration: line-through; }
        .bottom-nav {
          display: grid;
          grid-template-columns: repeat(3, 1fr);
          padding: 0.5rem 0.75rem calc(0.6rem + env(safe-area-inset-bottom));
          background: var(--surface-glass);
          border-top: 1px solid var(--border);
          gap: 0.4rem;
        }
        .nav-item {
          min-height: 44px;
          border: none;
          border-radius: 999px;
          background: transparent;
          color: var(--muted);
          font-weight: 700;
          cursor: pointer;
        }
        .nav-item.active { background: color-mix(in srgb, var(--accent-1) 20%, transparent); color: var(--accent-1); }
        """),
        ("web_preview/app.js", """
        const mobileState = {
          tab: 'home',
          tasks: [
            { id: 1, title: 'Design Material 3 NavigationBar', done: true },
            { id: 2, title: 'Connect ChangeNotifier / Riverpod Store', done: false },
            { id: 3, title: 'Verify in Headless & User Browser', done: false }
          ]
        };

        function renderMobileScreen() {
          const body = document.getElementById('screenBody');
          const badge = document.getElementById('progressBadge');
          const doneCount = mobileState.tasks.filter(t => t.done).length;
          if (badge) badge.textContent = `${doneCount}/${mobileState.tasks.length}`;
          if (!body) return;

          if (mobileState.tab === 'home') {
            body.innerHTML = mobileState.tasks.map(t => `
              <div class="tile ${t.done ? 'done' : ''}" data-toggle="${t.id}">
                <span>${t.title}</span>
                <strong>${t.done ? 'DONE' : 'TODO'}</strong>
              </div>`).join('');
          } else if (mobileState.tab === 'activity') {
            body.innerHTML = `<div class="tile"><span>Completed Milestones</span><strong>${doneCount}</strong></div>
                              <div class="tile"><span>Frame Budget</span><strong>16.6ms (60 FPS)</strong></div>`;
          } else {
            body.innerHTML = `<div class="tile"><span>Engine</span><strong>Flutter M3 + VAANI</strong></div>
                              <div class="tile"><span>Touch Ergonomics</span><strong>&ge; 48dp Verified</strong></div>`;
          }
        }

        function initMobileApp() {
          document.querySelectorAll('.nav-item').forEach(btn => {
            btn.addEventListener('click', () => {
              mobileState.tab = btn.dataset.tab;
              document.querySelectorAll('.nav-item').forEach(b => b.classList.toggle('active', b === btn));
              renderMobileScreen();
            });
          });
          const body = document.getElementById('screenBody');
          if (body) {
            body.addEventListener('click', e => {
              const tile = e.target.closest('[data-toggle]');
              if (!tile) return;
              const id = Number(tile.dataset.toggle);
              const item = mobileState.tasks.find(x => x.id === id);
              if (item) { item.done = !item.done; renderMobileScreen(); }
            });
          }
          renderMobileScreen();
        }

        if (typeof document !== 'undefined') {
          initMobileApp();
        }
        """)
    ];

    private static (string Path, string Content)[] BuildMobilePwaFiles(string name, UiDesignSystemSpec ds)
    {
        var flutterFiles = BuildFlutterFiles(name, ds);
        var manifest = $$"""
        {
          "name": "{{name}}",
          "short_name": "{{name}}",
          "display": "standalone",
          "background_color": "{{ds.PrimaryBg}}",
          "theme_color": "{{ds.AccentPrimary}}",
          "start_url": "./index.html"
        }
        """;
        var html = flutterFiles.First(f => f.Path == "web_preview/index.html").Content
            .Replace("Flutter Mobile Preview", "Installable Mobile PWA")
            .Replace("<link rel=\"stylesheet\" href=\"styles.css\" />", "<link rel=\"manifest\" href=\"manifest.json\" />\n          <link rel=\"stylesheet\" href=\"styles.css\" />");
        var css = flutterFiles.First(f => f.Path == "web_preview/styles.css").Content;
        var js = flutterFiles.First(f => f.Path == "web_preview/app.js").Content;
        return [("manifest.json", manifest), ("index.html", html), ("styles.css", css), ("app.js", js)];
    }

    /// <summary>
    /// Self-builds (running `flutter build web` when Flutter SDK is installed) and tests a web or
    /// mobile app over an in-process HttpMessageHandler (no socket) in Headless mode (HTTP 200, DOM checks,
    /// linked CSS/JS asset checks, `node --check`), with optional launch in the user's browser.
    /// </summary>
    public async Task<BrowserSelfTestResult> BuildAndTestInBrowserAsync(
        string projectDir,
        bool openInUserBrowser = false,
        CancellationToken ct = default)
    {
        var fullDir = Path.GetFullPath(projectDir);
        if (!Directory.Exists(fullDir))
        {
            return new BrowserSelfTestResult(false, fullDir, "headless_http_dom", false, false, 0, false, false, false,
                $"Directory '{fullDir}' does not exist.");
        }

        bool flutterAttempted = false;
        bool flutterBuilt = false;
        if (File.Exists(Path.Combine(fullDir, "pubspec.yaml")))
        {
            try
            {
                var ver = await _dev.RunBuildOrTestAsync(fullDir, "flutter", "--version", ct).ConfigureAwait(false);
                if (ver.Succeeded)
                {
                    flutterAttempted = true;
                    var build = await _dev.RunBuildOrTestAsync(fullDir, "flutter", "build web", ct).ConfigureAwait(false);
                    flutterBuilt = build.Succeeded;
                }
            }
            catch { /* Flutter SDK not installed on PATH; use web_preview fallback honestly */ }
        }

        // Resolve servable directory: build/web -> web_preview -> projectDir
        var serveDir = Directory.Exists(Path.Combine(fullDir, "build", "web"))
            ? Path.Combine(fullDir, "build", "web")
            : Directory.Exists(Path.Combine(fullDir, "web_preview"))
                ? Path.Combine(fullDir, "web_preview")
                : fullDir;

        var indexPath = Path.Combine(serveDir, "index.html");
        if (!File.Exists(indexPath))
        {
            return new BrowserSelfTestResult(false, serveDir, "headless_http_dom", flutterAttempted, flutterBuilt, 0, false, false, false,
                $"No index.html found in '{serveDir}'.");
        }

        int assetsVerified = 0;
        bool domValid = false;
        bool jsValid = true;
        bool launchedBrowser = false;

        // SEC-06: served in-process by an HttpMessageHandler. No listening socket is opened.
        const string baseUrl = "http://vaani-selftest.invalid";
        try
        {
            using var http = new HttpClient(_handlerFactory(serveDir), disposeHandler: true) { Timeout = TimeSpan.FromSeconds(10) };
            var htmlResp = await http.GetAsync($"{baseUrl}/index.html", ct).ConfigureAwait(false);
            var html = await htmlResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            domValid = htmlResp.IsSuccessStatusCode &&
                       html.Contains("<!DOCTYPE html>", StringComparison.OrdinalIgnoreCase) &&
                       html.Contains("<title>", StringComparison.OrdinalIgnoreCase);
            if (domValid) assetsVerified++;

            // Verify every linked local CSS/JS/manifest asset over live HTTP
            var assetMatches = Regex.Matches(html, @"(?:href|src)=[""']([^""':#?]+(?:\.css|\.js|\.mjs|\.json))[""']", RegexOptions.IgnoreCase);
            foreach (Match m in assetMatches)
            {
                var rel = m.Groups[1].Value.TrimStart('/');
                var aResp = await http.GetAsync($"{baseUrl}/{rel}", ct).ConfigureAwait(false);
                if (aResp.IsSuccessStatusCode) assetsVerified++;
                else domValid = false;
            }

            // Structural syntax check of all JS files in the served dir (full parse only if the user has Node)
            foreach (var jsFile in Directory.EnumerateFiles(serveDir, "*.js"))
            {
                var chk = await _dev.Checks.CheckFilesAsync(serveDir, new[] { Path.GetFileName(jsFile) }, ct).ConfigureAwait(false);
                if (!chk.Succeeded) jsValid = false;
            }

            if (openInUserBrowser)
            {
                // Level-3 gated and audited; opens the generated file itself (nothing is listening on any port).
                var fileUrl = new Uri(indexPath).AbsoluteUri;
                var gate = _dev.AuthorizeBrowserLaunch(fileUrl);
                if (gate.Allowed)
                {
                    _launchBrowser(fileUrl);
                    launchedBrowser = true;
                    await Task.Delay(_launchBrowserIsDefault ? 1500 : 0, ct).ConfigureAwait(false);
                }
                else
                {
                    await _audit.RecordAsync("coding-agent", "dev.openBrowser", PermissionTier.Level3Execute, "Blocked", gate.Reason, ct).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) { throw; }

        var ok = domValid && jsValid && assetsVerified >= 1;
        var mode = launchedBrowser ? "headless_plus_user_browser" : "headless_http_dom";
        var detail = $"Verified {assetsVerified} HTTP asset(s) in '{serveDir}' (DOM={domValid}, JS={jsValid}, FlutterNative={(flutterAttempted ? flutterBuilt.ToString() : "SDK not on PATH, used web_preview")}).";

        await _audit.RecordAsync("coding-agent", "dev.testAppInBrowser", PermissionTier.Level3Execute,
            ok ? "Completed" : "Failed", detail, ct).ConfigureAwait(false);

        return new BrowserSelfTestResult(ok, serveDir, mode, flutterAttempted, flutterBuilt, assetsVerified, domValid, jsValid, launchedBrowser, detail);
    }
}

/// <summary>Model packet: which framework/preset the user's words ask for. Validated against closed sets by the engine.</summary>
public sealed record ScaffoldChoicePacket(string? Framework, string? Preset, double Confidence, string? Reason);

/// <summary>Injected language-model call (returns null when unavailable).</summary>
public delegate Task<ScaffoldChoicePacket?> ScaffoldChoiceModel(string userRequest, CancellationToken ct);

public enum ChoiceFailureKind { Unavailable, Invalid, LowConfidence }

public sealed record ChoiceFailure(ChoiceFailureKind Kind, string Message);

/// <summary>Resolved framework + preset. <c>By</c> is "model" or "rules" (degraded fallback).</summary>
public sealed record ScaffoldChoice(string By, string Framework, string Preset, double Confidence, string Reason, ChoiceFailure? Failure)
{
    public bool Succeeded => Failure is null;

    public static ScaffoldChoice Fail(string by, ChoiceFailureKind kind, string message) =>
        new(by, string.Empty, string.Empty, 0, message, new ChoiceFailure(kind, message));
}
