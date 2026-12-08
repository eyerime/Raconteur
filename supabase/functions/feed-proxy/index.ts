import { XMLParser } from "npm:fast-xml-parser@4.5.0";

const ALLOWED_EXACT_ORIGINS = new Set<string>([
  "https://raconteur-steel.vercel.app",
  ...(Deno.env.get("ALLOWED_ORIGINS") ?? "")
    .split(",")
    .map((s) => s.trim())
    .filter(Boolean),
]);

function isAllowedOrigin(origin: string): boolean {
  if (ALLOWED_EXACT_ORIGINS.has(origin)) return true;
  if (/^https:\/\/raconteur-[a-z0-9-]+\.vercel\.app$/i.test(origin)) return true;
  if (/^https?:\/\/(localhost|127\.0\.0\.1)(:\d+)?$/i.test(origin)) return true;
  return false;
}

function buildCorsHeaders(origin: string | null): Record<string, string> {
  const headers: Record<string, string> = {
    "Access-Control-Allow-Headers": "authorization, x-client-info, apikey, content-type",
    "Access-Control-Allow-Methods": "POST, OPTIONS",
    "Vary": "Origin",
  };
  if (origin && isAllowedOrigin(origin)) {
    headers["Access-Control-Allow-Origin"] = origin;
  }
  return headers;
}

function requireAuthenticatedUser(req: Request): void {
  const auth = req.headers.get("authorization") ?? "";
  if (!auth.startsWith("Bearer ")) {
    throw new ProxyError("Authentication required.", 401);
  }
  const token = auth.slice(7).trim();
  const parts = token.split(".");
  if (parts.length !== 3) {
    throw new ProxyError("Authentication required.", 401);
  }
  try {
    const base64 = parts[1].replace(/-/g, "+").replace(/_/g, "/");
    const padded = base64.padEnd(base64.length + ((4 - (base64.length % 4)) % 4), "=");
    const payload = JSON.parse(new TextDecoder().decode(Uint8Array.from(atob(padded), (c) => c.charCodeAt(0))));
    if (payload?.role !== "authenticated" || typeof payload?.sub !== "string" || payload.sub.length === 0) {
      throw new ProxyError("Authenticated user session required.", 401);
    }
    if (typeof payload?.exp === "number" && payload.exp * 1000 <= Date.now()) {
      throw new ProxyError("Session expired.", 401);
    }
  } catch (err) {
    if (err instanceof ProxyError) throw err;
    throw new ProxyError("Authentication required.", 401);
  }
}

const USER_AGENT = "web:raconteur:v1.0 (by /u/raconteur_reader)";
const FETCH_TIMEOUT_MS = 12_000;
const MAX_REDIRECTS = 3;
const MAX_RESPONSE_BYTES = 2 * 1024 * 1024;
const REDIRECT_STATUSES = new Set([301, 302, 303, 307, 308]);
const EPISODES_CACHE_TTL_MS = 5 * 60 * 1000;
const STORY_CACHE_TTL_MS = 10 * 60 * 1000;
const MAX_CACHE_ENTRIES = 100;
const RETRY_BASE_DELAY_MS = 300;

interface CacheEntry {
  value: unknown;
  expiresAt: number;
}

const responseCache = new Map<string, CacheEntry>();

async function withCache<T>(key: string, ttlMs: number, loader: () => Promise<T>): Promise<T> {
  const now = Date.now();
  const existing = responseCache.get(key);
  if (existing && existing.expiresAt > now) {
    responseCache.delete(key);
    responseCache.set(key, existing);
    return existing.value as T;
  }
  if (existing) responseCache.delete(key);

  const value = await loader();
  const saveNow = Date.now();
  if (responseCache.size >= MAX_CACHE_ENTRIES) {
    for (const [k, v] of responseCache) {
      if (v.expiresAt <= saveNow) responseCache.delete(k);
    }
    while (responseCache.size >= MAX_CACHE_ENTRIES) {
      const oldest = responseCache.keys().next().value;
      if (!oldest) break;
      responseCache.delete(oldest);
    }
  }
  responseCache.set(key, { value, expiresAt: saveNow + ttlMs });
  return value;
}

const DEFAULT_SUBREDDITS: Record<string, string> = {
  nosleep: "nosleep",
  tifu: "TIFU",
  aita: "AmItheAsshole",
};

const xmlParser = new XMLParser({
  ignoreAttributes: false,
  attributeNamePrefix: "@_",
  textNodeName: "#text",
  trimValues: true,
  parseTagValue: false,
});

interface EpisodeDto {
  id: string;
  channelId: string;
  title: string;
  author: string;
  published: string;
  minutes: number;
  link: string;
  paragraphs: string[];
}

interface CommentDto {
  id: string;
  episodeId: string;
  parentId: string | null;
  author: string;
  isOP: boolean;
  score: number;
  mins: number;
  text: string;
  depth: number;
  isUpdate: boolean;
}

interface PreviewItemDto {
  title: string;
  author: string;
  minutes: number;
}

class ProxyError extends Error {
  constructor(message: string, public status = 400) {
    super(message);
  }
}

function jsonResponse(body: unknown, status = 200, cors: Record<string, string> = {}): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { ...cors, "Content-Type": "application/json" },
  });
}

function parseIpv4Octets(ip: string): number[] | null {
  const parts = ip.split(".");
  if (parts.length !== 4) return null;
  const octets: number[] = [];
  for (const part of parts) {
    if (!/^\d{1,3}$/.test(part)) return null;
    const n = Number(part);
    if (n < 0 || n > 255) return null;
    octets.push(n);
  }
  return octets;
}

function isPrivateOrReservedIpv4Octets(octets: number[]): boolean {
  const [a, b, c] = octets;
  if (a === 0) return true; // 0.0.0.0/8
  if (a === 10) return true; // 10.0.0.0/8
  if (a === 100 && b >= 64 && b <= 127) return true; // 100.64.0.0/10 CGNAT
  if (a === 127) return true; // 127.0.0.0/8 loopback
  if (a === 169 && b === 254) return true; // 169.254.0.0/16 link-local / metadata
  if (a === 172 && b >= 16 && b <= 31) return true; // 172.16.0.0/12 private
  if (a === 192 && b === 0 && c === 0) return true; // 192.0.0.0/24
  if (a === 192 && b === 0 && c === 2) return true; // 192.0.2.0/24 TEST-NET-1
  if (a === 192 && b === 168) return true; // 192.168.0.0/16 private
  if (a === 198 && (b === 18 || b === 19)) return true; // 198.18.0.0/15 benchmarking
  if (a === 198 && b === 51 && c === 100) return true; // 198.51.100.0/24 TEST-NET-2
  if (a === 203 && b === 0 && c === 113) return true; // 203.0.113.0/24 TEST-NET-3
  if (a >= 224) return true; // 224.0.0.0/4 multicast & 240.0.0.0/4 reserved
  return false;
}

function parseIpv6Hextets(raw: string): number[] | null {
  const stripped = raw.replace(/^\[|\]$/g, "").split("%")[0].toLowerCase();
  if (!stripped.includes(":")) return null;

  let working = stripped;
  const lastColon = working.lastIndexOf(":");
  const tail = working.slice(lastColon + 1);
  if (tail.includes(".")) {
    const octets = parseIpv4Octets(tail);
    if (!octets) return null;
    const h1 = ((octets[0] << 8) | octets[1]).toString(16);
    const h2 = ((octets[2] << 8) | octets[3]).toString(16);
    working = `${working.slice(0, lastColon)}:${h1}:${h2}`;
  }

  const dblIdx = working.indexOf("::");
  if (dblIdx !== -1 && working.indexOf("::", dblIdx + 2) !== -1) return null;

  const [leftRaw, rightRaw] = dblIdx === -1 ? [working, null] : [working.slice(0, dblIdx), working.slice(dblIdx + 2)];
  const left = leftRaw ? leftRaw.split(":") : [];
  const right = rightRaw ? rightRaw.split(":") : [];

  if (dblIdx === -1 && left.length !== 8) return null;
  const total = left.length + right.length;
  if (dblIdx !== -1 && total >= 8) return null;

  const missing = dblIdx === -1 ? 0 : 8 - total;
  const full = [...left, ...Array(missing).fill("0"), ...right];
  if (full.length !== 8) return null;

  const hextets: number[] = [];
  for (const h of full) {
    if (!/^[0-9a-f]{1,4}$/.test(h)) return null;
    hextets.push(parseInt(h, 16));
  }
  return hextets;
}

function isPrivateOrReservedIpv6(raw: string): boolean {
  const h = parseIpv6Hextets(raw);
  if (!h) return true;

  const isAllZero = h.every((x) => x === 0);
  if (isAllZero) return true; // ::/128
  if (h.slice(0, 7).every((x) => x === 0) && h[7] === 1) return true; // ::1/128

  const isV4Mapped = h[0] === 0 && h[1] === 0 && h[2] === 0 && h[3] === 0 && h[4] === 0 && (h[5] === 0xffff || h[5] === 0);
  const isNat64 = h[0] === 0x0064 && h[1] === 0xff9b && h[2] === 0 && h[3] === 0 && h[4] === 0 && h[5] === 0;
  if (isV4Mapped || isNat64) {
    const octets = [h[6] >> 8, h[6] & 0xff, h[7] >> 8, h[7] & 0xff];
    return isPrivateOrReservedIpv4Octets(octets);
  }

  if (h[0] === 0x2002) {
    const octets = [h[1] >> 8, h[1] & 0xff, h[2] >> 8, h[2] & 0xff];
    if (isPrivateOrReservedIpv4Octets(octets)) return true;
  }

  if ((h[0] & 0xfe00) === 0xfc00) return true; // fc00::/7 unique local
  if ((h[0] & 0xffc0) === 0xfe80) return true; // fe80::/10 link-local
  if ((h[0] & 0xffc0) === 0xfec0) return true; // fec0::/10 deprecated site-local
  if ((h[0] & 0xff00) === 0xff00) return true; // ff00::/8 multicast
  if (h[0] === 0x2001 && h[1] === 0x0db8) return true; // 2001:db8::/32 documentation
  if (h[0] === 0x0100 && h[1] === 0 && h[2] === 0 && h[3] === 0) return true; // 100::/64 discard

  return false;
}

function isBlockedHostOrIp(rawHost: string): boolean {
  const host = rawHost.replace(/^\[|\]$/g, "").replace(/\.+$/, "").toLowerCase();
  if (!host) return true;

  if (
    host === "localhost" ||
    host.endsWith(".localhost") ||
    host.endsWith(".local") ||
    host.endsWith(".internal") ||
    host.endsWith(".home.arpa")
  ) {
    return true;
  }

  if (host.includes(":")) {
    return isPrivateOrReservedIpv6(host);
  }

  const ipv4 = parseIpv4Octets(host);
  if (ipv4) {
    return isPrivateOrReservedIpv4Octets(ipv4);
  }

  return !host.includes(".");
}

function validatePublicHttpUrl(raw: string): URL {
  let url: URL;
  try {
    url = new URL(raw.trim());
  } catch {
    throw new ProxyError("That doesn't look like a valid URL. Start with https://", 400);
  }

  if (url.protocol !== "http:" && url.protocol !== "https:") {
    throw new ProxyError("Only http:// and https:// feed URLs are supported.", 400);
  }

  if (url.username || url.password) {
    throw new ProxyError("Feed URLs with embedded credentials are not supported.", 400);
  }

  if (isBlockedHostOrIp(url.hostname)) {
    throw new ProxyError("That feed URL cannot be fetched from the server.", 400);
  }

  return url;
}

async function assertPublicDns(hostname: string): Promise<void> {
  const host = hostname.replace(/^\[|\]$/g, "").replace(/\.+$/, "").toLowerCase();
  if (host.includes(":") || parseIpv4Octets(host)) return;

  const resolveDns = (Deno as unknown as {
    resolveDns?: (query: string, recordType: "A" | "AAAA") => Promise<string[]>;
  }).resolveDns;
  if (typeof resolveDns !== "function") return;

  const results = await Promise.allSettled([
    resolveDns(host, "A"),
    resolveDns(host, "AAAA"),
  ]);

  for (const result of results) {
    if (result.status !== "fulfilled" || !Array.isArray(result.value)) continue;
    for (const ip of result.value) {
      if (isBlockedHostOrIp(String(ip))) {
        throw new ProxyError("That feed URL cannot be fetched from the server.", 400);
      }
    }
  }
}

async function fetchWithTimeout(url: string, accept: string, timeoutMs = FETCH_TIMEOUT_MS): Promise<Response> {
  const controller = new AbortController();
  const timer = setTimeout(() => controller.abort(), timeoutMs);
  let currentUrl = url;

  try {
    for (let hop = 0; hop <= MAX_REDIRECTS; hop++) {
      const parsed = validatePublicHttpUrl(currentUrl);
      await assertPublicDns(parsed.hostname);

      const res = await fetch(parsed.toString(), {
        signal: controller.signal,
        redirect: "manual",
        headers: {
          "User-Agent": USER_AGENT,
          "Accept": accept,
        },
      });

      if (!REDIRECT_STATUSES.has(res.status)) {
        return res;
      }

      await res.body?.cancel().catch(() => {});
      const location = res.headers.get("location");
      if (!location) {
        throw new ProxyError("Feed returned an invalid redirect.", 502);
      }
      if (hop === MAX_REDIRECTS) {
        throw new ProxyError("This feed redirected too many times.", 502);
      }
      currentUrl = new URL(location, parsed).toString();
    }

    throw new ProxyError("This feed redirected too many times.", 502);
  } catch (err) {
    if (err instanceof ProxyError) throw err;
    if (err instanceof DOMException && err.name === "AbortError") {
      throw new ProxyError("The feed took too long to respond. Try again.", 504);
    }
    throw new ProxyError("Couldn't reach this feed right now. Try again.", 502);
  } finally {
    clearTimeout(timer);
  }
}

function computeRetryDelayMs(res: Response, attempt: number): number {
  const retryAfter = res.headers.get("retry-after");
  if (retryAfter) {
    const secs = Number(retryAfter);
    if (!Number.isNaN(secs) && secs >= 0) {
      return Math.min(2000, Math.max(100, secs * 1000));
    }
  }
  return RETRY_BASE_DELAY_MS * Math.pow(2, attempt);
}

async function fetchWithRetry(
  url: string,
  accept: string,
  timeoutMs = FETCH_TIMEOUT_MS,
  maxRetries = 2,
): Promise<Response> {
  for (let attempt = 0; ; attempt++) {
    const res = await fetchWithTimeout(url, accept, timeoutMs);
    if ((res.status === 429 || (res.status >= 500 && res.status <= 599)) && attempt < maxRetries) {
      const delayMs = computeRetryDelayMs(res, attempt);
      await res.body?.cancel().catch(() => {});
      await new Promise((resolve) => setTimeout(resolve, delayMs));
      continue;
    }
    return res;
  }
}

function assertAllowedContentType(res: Response, expected: "feed" | "json"): void {
  const raw = res.headers.get("content-type") ?? "";
  const mediaType = raw.split(";")[0].trim().toLowerCase();
  if (!mediaType) return;

  if (expected === "json") {
    if (mediaType === "application/json" || mediaType === "text/json" || mediaType.endsWith("+json")) {
      return;
    }
    throw new ProxyError("Upstream server returned an unexpected response type.", 502);
  }

  if (
    mediaType.includes("xml") ||
    mediaType.includes("rss") ||
    mediaType.includes("atom") ||
    mediaType === "text/plain" ||
    mediaType === "application/json" ||
    mediaType.endsWith("+xml") ||
    mediaType.endsWith("+json")
  ) {
    return;
  }

  throw new ProxyError("This URL didn't return an RSS or Atom feed.", 400);
}

async function readTextWithLimit(res: Response, maxBytes = MAX_RESPONSE_BYTES): Promise<string> {
  const contentLength = res.headers.get("content-length");
  if (contentLength && Number(contentLength) > maxBytes) {
    await res.body?.cancel().catch(() => {});
    throw new ProxyError("This feed response is too large (over 2 MB).", 413);
  }

  if (!res.body) return "";
  const reader = res.body.getReader();
  const decoder = new TextDecoder();
  const chunks: string[] = [];
  let totalBytes = 0;

  try {
    while (true) {
      const { done, value } = await reader.read();
      if (done) break;
      totalBytes += value.byteLength;
      if (totalBytes > maxBytes) {
        await reader.cancel().catch(() => {});
        throw new ProxyError("This feed response is too large (over 2 MB).", 413);
      }
      chunks.push(decoder.decode(value, { stream: true }));
    }
    chunks.push(decoder.decode());
    return chunks.join("");
  } finally {
    reader.releaseLock();
  }
}

async function readJsonWithLimit(res: Response, maxBytes = MAX_RESPONSE_BYTES): Promise<unknown> {
  assertAllowedContentType(res, "json");
  const text = await readTextWithLimit(res, maxBytes);
  try {
    return JSON.parse(text);
  } catch {
    throw new ProxyError("Upstream server returned invalid JSON.", 502);
  }
}

function extractSubredditFromUrl(rawUrl: string): string | null {
  const match = rawUrl.match(/^https?:\/\/(?:www\.|old\.|new\.)?reddit\.com\/r\/([A-Za-z0-9_]+)/i);
  return match ? match[1] : null;
}

function extractRedditPostId(episodeId: string, link?: string): string | null {
  const idMatch = episodeId.match(/^reddit:[^:]+:([A-Za-z0-9]+)$/);
  if (idMatch) return idMatch[1];
  if (link) {
    const linkMatch = link.match(/reddit\.com\/r\/[^/]+\/comments\/([A-Za-z0-9]+)/i);
    if (linkMatch) return linkMatch[1];
  }
  return null;
}

function buildRedditPostJsonUrl(postId: string, link?: string): string {
  if (link) {
    const match = link.match(/^https?:\/\/(?:www\.|old\.|new\.)?reddit\.com(\/r\/[A-Za-z0-9_]+\/comments\/[A-Za-z0-9]+[^?#]*)/i);
    if (match) {
      return `https://www.reddit.com${match[1].replace(/\/$/, "")}.json?limit=60&depth=4&raw_json=1`;
    }
  }
  return `https://www.reddit.com/comments/${encodeURIComponent(postId)}.json?limit=60&depth=4&raw_json=1`;
}

function decodeEntities(text: string): string {
  return text
    .replace(/&#x([0-9a-fA-F]+);/g, (_, hex) => String.fromCodePoint(parseInt(hex, 16)))
    .replace(/&#(\d+);/g, (_, dec) => String.fromCodePoint(parseInt(dec, 10)))
    .replace(/&nbsp;/gi, " ")
    .replace(/&amp;/gi, "&")
    .replace(/&lt;/gi, "<")
    .replace(/&gt;/gi, ">")
    .replace(/&quot;/gi, '"')
    .replace(/&#39;|&apos;/gi, "'")
    .replace(/&mdash;/gi, "—")
    .replace(/&ndash;/gi, "–")
    .replace(/&hellip;/gi, "…")
    .replace(/&lsquo;/gi, "‘")
    .replace(/&rsquo;/gi, "’")
    .replace(/&ldquo;/gi, "“")
    .replace(/&rdquo;/gi, "”");
}

function cleanMarkdownToParagraphs(raw: string): string[] {
  const decoded = decodeEntities(raw)
    .replace(/\r\n/g, "\n")
    .replace(/\[([^\]]+)\]\((https?:\/\/[^)]+)\)/g, "$1")
    .replace(/^\s{0,3}#{1,6}\s+/gm, "")
    .replace(/^\s*>\s?/gm, "")
    .replace(/\*\*\*([^*]+)\*\*\*/g, "$1")
    .replace(/\*\*([^*]+)\*\*/g, "$1")
    .replace(/\*([^*\n]+)\*/g, "$1")
    .replace(/___([^_]+)___/g, "$1")
    .replace(/__([^_]+)__/g, "$1")
    .replace(/~~([^~]+)~~/g, "$1")
    .replace(/`([^`]+)`/g, "$1")
    .replace(/&#x200B;/g, "")
    .replace(/\u200B/g, "");

  return decoded
    .split(/\n{2,}/)
    .map((p) => p.replace(/\s+/g, " ").trim())
    .filter((p) => p.length > 0 && p !== "---" && p !== "***");
}

function cleanHtmlToParagraphs(rawHtml: string): string[] {
  const withBreaks = rawHtml
    .replace(/<script[\s\S]*?<\/script>/gi, "")
    .replace(/<style[\s\S]*?<\/style>/gi, "")
    .replace(/<\/(p|div|li|blockquote|h[1-6]|tr)>/gi, "\n\n")
    .replace(/<br\s*\/?>/gi, "\n")
    .replace(/<[^>]+>/g, " ");

  const decoded = decodeEntities(withBreaks).replace(/\r\n/g, "\n");
  return decoded
    .split(/\n{2,}/)
    .map((p) => p.replace(/\s+/g, " ").trim())
    .filter((p) => p.length > 0);
}

function estimateMinutes(paragraphs: string[]): number {
  const words = paragraphs.join(" ").split(/\s+/).filter(Boolean).length;
  return Math.max(1, Math.round(words / 150));
}

function formatRelativeTime(unixSeconds: number): string {
  const diffSec = Math.max(0, Math.floor(Date.now() / 1000) - unixSeconds);
  if (diffSec < 60) return "just now";
  const mins = Math.floor(diffSec / 60);
  if (mins < 60) return `${mins}m ago`;
  const hours = Math.floor(mins / 60);
  if (hours < 24) return `${hours}h ago`;
  const days = Math.floor(hours / 24);
  if (days < 30) return `${days}d ago`;
  const months = Math.floor(days / 30);
  return `${months}mo ago`;
}

function parseDateSeconds(dateStr?: string): number {
  if (!dateStr) return Math.floor(Date.now() / 1000);
  const ms = Date.parse(dateStr);
  return Number.isNaN(ms) ? Math.floor(Date.now() / 1000) : Math.floor(ms / 1000);
}

function hashId(input: string): string {
  let h = 2166136261;
  for (let i = 0; i < input.length; i++) {
    h ^= input.charCodeAt(i);
    h = Math.imul(h, 16777619);
  }
  return (h >>> 0).toString(36);
}

function textOf(node: unknown): string {
  if (node == null) return "";
  if (typeof node === "string" || typeof node === "number") return String(node);
  if (typeof node === "object" && "#text" in (node as Record<string, unknown>)) {
    return String((node as Record<string, unknown>)["#text"] ?? "");
  }
  return "";
}

function asArray<T>(val: T | T[] | undefined | null): T[] {
  if (val == null) return [];
  return Array.isArray(val) ? val : [val];
}

function mapRedditPost(p: Record<string, unknown>, subreddit: string, channelId: string): EpisodeDto | null {
  if (!p || p.stickied || p.removed_by_category) return null;
  const title = decodeEntities(String(p.title ?? "")).trim();
  if (!title) return null;

  const rawBody = typeof p.selftext === "string" ? p.selftext.trim() : "";
  if (rawBody === "[deleted]" || rawBody === "[removed]") return null;

  let paragraphs = rawBody ? cleanMarkdownToParagraphs(rawBody) : [];
  if (paragraphs.length === 0) {
    paragraphs = p.url && !String(p.url).includes(String(p.permalink ?? ""))
      ? [`Linked post: ${p.url}`]
      : [title];
  }

  const authorRaw = String(p.author ?? "unknown");
  if (authorRaw === "[deleted]") return null;
  const author = authorRaw.startsWith("u/") ? authorRaw : `u/${authorRaw}`;
  const permalink = String(p.permalink ?? "");
  const link = permalink ? `https://www.reddit.com${permalink}` : String(p.url ?? "");

  return {
    id: `reddit:${subreddit}:${p.id}`,
    channelId,
    title,
    author,
    published: formatRelativeTime(Number(p.created_utc ?? Date.now() / 1000)),
    minutes: estimateMinutes(paragraphs),
    link,
    paragraphs,
  };
}

async function fetchRedditEpisodes(subreddit: string, channelId: string): Promise<{ name: string; episodes: EpisodeDto[] }> {
  try {
    const arcticUrl = `https://arctic-shift.photon-reddit.com/api/posts/search?subreddit=${encodeURIComponent(subreddit)}&limit=18&sort=desc`;
    const res = await fetchWithRetry(arcticUrl, "application/json", 8000, 1);
    if (res.ok) {
      const payload = await readJsonWithLimit(res) as { data?: unknown };
      const rows = payload?.data;
      if (Array.isArray(rows)) {
        const sorted = [...rows].sort(
          (a, b) => Number((b as Record<string, unknown>)?.created_utc ?? 0) - Number((a as Record<string, unknown>)?.created_utc ?? 0),
        );
        const episodes = sorted
          .map((p) => mapRedditPost(p as Record<string, unknown>, subreddit, channelId))
          .filter((e): e is EpisodeDto => e !== null && e.paragraphs.length > 0);
        if (episodes.length > 0) return { name: `r/${subreddit}`, episodes };
      }
    } else {
      await res.body?.cancel().catch(() => {});
    }
  } catch {
    // Fall through to direct Reddit JSON
  }

  try {
    const jsonUrl = `https://www.reddit.com/r/${encodeURIComponent(subreddit)}/hot.json?limit=18&raw_json=1`;
    const res = await fetchWithRetry(jsonUrl, "application/json", 5000, 1);
    if (res.ok) {
      const payload = await readJsonWithLimit(res) as { data?: { children?: unknown[] } };
      const children = payload?.data?.children;
      if (Array.isArray(children)) {
        const episodes = children
          .map((c) => mapRedditPost((c as Record<string, unknown>)?.data as Record<string, unknown>, subreddit, channelId))
          .filter((e): e is EpisodeDto => e !== null);
        if (episodes.length > 0) return { name: `r/${subreddit}`, episodes };
      }
    } else {
      await res.body?.cancel().catch(() => {});
    }
  } catch {
    // Fall through to Reddit Atom RSS
  }

  try {
    const rssUrl = `https://www.reddit.com/r/${encodeURIComponent(subreddit)}/.rss`;
    const res = await fetchWithRetry(
      rssUrl,
      "application/atom+xml, application/xml, text/xml;q=0.9, */*;q=0.8",
      5000,
      1,
    );
    if (res.ok) {
      assertAllowedContentType(res, "feed");
      const xml = await readTextWithLimit(res);
      const parsed = parseXmlFeed(xml, rssUrl, channelId);
      if (parsed.episodes.length > 0) return parsed;
    } else {
      await res.body?.cancel().catch(() => {});
    }
  } catch {
    // Throw clean error below
  }

  throw new ProxyError(`Couldn't load r/${subreddit} right now. Try again in a moment.`, 502);
}

function parseXmlFeed(xmlText: string, sourceUrl: string, channelId: string): { name: string; episodes: EpisodeDto[] } {
  let doc: Record<string, unknown>;
  try {
    doc = xmlParser.parse(xmlText);
  } catch {
    throw new ProxyError("This URL didn't return a valid RSS or Atom feed.", 400);
  }

  const host = new URL(sourceUrl).hostname.replace(/^www\./, "");

  // RSS 2.0 or RDF
  const rssChannel = (doc.rss as Record<string, unknown> | undefined)?.channel as Record<string, unknown> | undefined
    ?? (doc["rdf:RDF"] as Record<string, unknown> | undefined)?.channel as Record<string, unknown> | undefined;

  if (rssChannel) {
    const feedTitle = decodeEntities(textOf(rssChannel.title)).trim() || host;
    const rawItems = asArray(
      rssChannel.item ?? (doc["rdf:RDF"] as Record<string, unknown> | undefined)?.item,
    ) as Record<string, unknown>[];

    const episodes: EpisodeDto[] = rawItems.slice(0, 25).map((item, idx) => {
      const title = decodeEntities(textOf(item.title)).trim() || `Episode ${idx + 1}`;
      const link = textOf(item.link).trim() || sourceUrl;
      const authorRaw = decodeEntities(textOf(item["dc:creator"] ?? item.author)).trim() || feedTitle;
      const pubSec = parseDateSeconds(textOf(item.pubDate ?? item["dc:date"]));
      const htmlBody = textOf(item["content:encoded"] ?? item.description ?? item.summary);
      let paragraphs = cleanHtmlToParagraphs(htmlBody);
      if (paragraphs.length === 0) paragraphs = [title];
      const guid = textOf(item.guid).trim() || link || `${sourceUrl}#${idx}`;

      return {
        id: `rss:${hashId(guid)}`,
        channelId,
        title,
        author: authorRaw,
        published: formatRelativeTime(pubSec),
        minutes: estimateMinutes(paragraphs),
        link,
        paragraphs,
      };
    });

    return { name: feedTitle, episodes };
  }

  // Atom
  const atomFeed = doc.feed as Record<string, unknown> | undefined;
  if (atomFeed) {
    let feedTitle = decodeEntities(textOf(atomFeed.title)).trim() || host;
    const redditSub = extractSubredditFromUrl(sourceUrl);
    if (redditSub) feedTitle = `r/${redditSub}`;

    const entries = asArray(atomFeed.entry) as Record<string, unknown>[];
    const episodes: EpisodeDto[] = entries.slice(0, 25).map((entry, idx) => {
      const title = decodeEntities(textOf(entry.title)).trim() || `Episode ${idx + 1}`;
      const links = asArray(entry.link) as Record<string, unknown>[];
      const altLink = links.find((l) => l["@_rel"] === "alternate" || !l["@_rel"]) ?? links[0];
      const link = String(altLink?.["@_href"] ?? textOf(entry.link) ?? sourceUrl).trim();

      const authorObj = entry.author as Record<string, unknown> | undefined;
      let authorRaw = decodeEntities(textOf(authorObj?.name ?? entry.author)).trim() || feedTitle;
      if (authorRaw.startsWith("/u/")) authorRaw = authorRaw.slice(1);

      const pubSec = parseDateSeconds(textOf(entry.published ?? entry.updated));
      const htmlBody = textOf(entry.content ?? entry.summary);
      let paragraphs = cleanHtmlToParagraphs(htmlBody);
      if (paragraphs.length === 0) paragraphs = [title];

      const entryId = textOf(entry.id).trim() || link || `${sourceUrl}#${idx}`;
      const redditMatch = link.match(/reddit\.com\/r\/([^/]+)\/comments\/([A-Za-z0-9]+)/i);
      const id = redditMatch
        ? `reddit:${redditMatch[1]}:${redditMatch[2]}`
        : `rss:${hashId(entryId)}`;

      return {
        id,
        channelId,
        title,
        author: authorRaw,
        published: formatRelativeTime(pubSec),
        minutes: estimateMinutes(paragraphs),
        link,
        paragraphs,
      };
    });

    return { name: feedTitle, episodes };
  }

  throw new ProxyError("This URL doesn't look like an RSS or Atom feed.", 400);
}

async function fetchFeedByUrl(rawUrl: string, channelId: string): Promise<{ name: string; url: string; episodes: EpisodeDto[] }> {
  const parsedUrl = validatePublicHttpUrl(rawUrl);
  const redditSub = extractSubredditFromUrl(parsedUrl.toString());
  if (redditSub) {
    const res = await fetchRedditEpisodes(redditSub, channelId);
    return { name: res.name, url: parsedUrl.toString(), episodes: res.episodes };
  }

  const res = await fetchWithRetry(
    parsedUrl.toString(),
    "application/rss+xml, application/atom+xml, application/xml, text/xml;q=0.9, */*;q=0.8",
  );
  if (!res.ok) {
    await res.body?.cancel().catch(() => {});
    throw new ProxyError(`Couldn't load this feed (HTTP ${res.status}). Check the URL and try again.`, 502);
  }
  assertAllowedContentType(res, "feed");
  const xml = await readTextWithLimit(res);
  const parsed = parseXmlFeed(xml, parsedUrl.toString(), channelId);
  if (parsed.episodes.length === 0) {
    throw new ProxyError("This feed has no episodes yet.", 400);
  }
  return { name: parsed.name, url: parsedUrl.toString(), episodes: parsed.episodes };
}

async function fetchRedditStory(episodeId: string, link?: string): Promise<EpisodeDto> {
  const postId = extractRedditPostId(episodeId, link);
  if (!postId) {
    throw new ProxyError("This story could not be found.", 404);
  }

  try {
    const arcticUrl = `https://arctic-shift.photon-reddit.com/api/posts/ids?ids=${encodeURIComponent(postId)}`;
    const res = await fetchWithRetry(arcticUrl, "application/json", 8000, 1);
    if (res.ok) {
      const payload = await readJsonWithLimit(res) as { data?: unknown[] };
      const p = payload?.data?.[0] as Record<string, unknown> | undefined;
      if (p) {
        const sub = String(p.subreddit ?? "reddit");
        const mapped = mapRedditPost(p, sub, sub.toLowerCase());
        if (mapped) return { ...mapped, id: episodeId };
      }
    } else {
      await res.body?.cancel().catch(() => {});
    }
  } catch {
    // Fall through to direct Reddit JSON
  }

  try {
    const jsonUrl = buildRedditPostJsonUrl(postId, link);
    const res = await fetchWithRetry(jsonUrl, "application/json", 5000, 1);
    if (res.status === 404) {
      await res.body?.cancel().catch(() => {});
      throw new ProxyError("This story could not be found.", 404);
    }
    if (res.ok) {
      const payload = await readJsonWithLimit(res) as Array<{ data?: { children?: Array<{ data?: Record<string, unknown> }> } }>;
      const p = payload?.[0]?.data?.children?.[0]?.data;
      if (!p) {
        throw new ProxyError("This story could not be found.", 404);
      }
      const sub = String(p.subreddit ?? "reddit");
      const mapped = mapRedditPost(p, sub, sub.toLowerCase());
      if (!mapped) {
        throw new ProxyError("This story could not be found.", 404);
      }
      return { ...mapped, id: episodeId };
    }
    await res.body?.cancel().catch(() => {});
  } catch (err) {
    if (err instanceof ProxyError && err.status === 404) throw err;
  }

  throw new ProxyError("Couldn't load this story. Try again.", 502);
}

function flattenRedditComments(children: unknown[], episodeId: string, postAuthor: string): CommentDto[] {
  const nowSec = Math.floor(Date.now() / 1000);
  const flat: CommentDto[] = [];

  function walk(nodes: unknown[], parentShortId: string | null, depth: number) {
    for (const node of nodes) {
      const item = node as Record<string, unknown>;
      if (item?.kind !== "t1") continue;
      const d = item.data as Record<string, unknown> | undefined;
      if (!d) continue;

      const authorRaw = String(d.author ?? "[deleted]");
      const bodyRaw = String(d.body ?? "").trim();
      if (d.stickied || authorRaw === "AutoModerator") continue;
      if (!bodyRaw || bodyRaw === "[deleted]" || bodyRaw === "[removed]") continue;

      const text = cleanMarkdownToParagraphs(bodyRaw).join("\n\n");
      if (!text) continue;

      const shortId = String(d.id ?? "");
      if (!shortId) continue;

      const effectivePostAuthor = postAuthor || String(d.link_author ?? "");
      const isOP = Boolean(d.is_submitter) || (effectivePostAuthor !== "" && authorRaw === effectivePostAuthor);
      const created = Number(d.created_utc ?? nowSec);
      const mins = Math.max(1, Math.round((nowSec - created) / 60));

      flat.push({
        id: `${episodeId}-${shortId}`,
        episodeId,
        parentId: parentShortId ? `${episodeId}-${parentShortId}` : null,
        author: authorRaw.startsWith("u/") ? authorRaw : `u/${authorRaw}`,
        isOP,
        score: typeof d.score === "number" ? d.score : 0,
        mins,
        text,
        depth,
        isUpdate: isOP && /\bupdate\b/i.test(bodyRaw),
      });

      const replies = (d.replies as Record<string, unknown> | undefined)?.data as Record<string, unknown> | undefined;
      if (replies && Array.isArray(replies.children) && depth < 3) {
        walk(replies.children, shortId, depth + 1);
      }
    }
  }

  walk(children, null, 0);
  return flat;
}

async function fetchRedditComments(episodeId: string, link?: string): Promise<CommentDto[]> {
  const postId = extractRedditPostId(episodeId, link);
  if (!postId) return [];

  try {
    const arcticUrl = `https://arctic-shift.photon-reddit.com/api/comments/tree?link_id=${encodeURIComponent(postId)}&limit=60`;
    const res = await fetchWithRetry(arcticUrl, "application/json", 8000, 1);
    if (res.ok) {
      const payload = await readJsonWithLimit(res) as { data?: unknown };
      const rootChildren = payload?.data;
      if (Array.isArray(rootChildren)) {
        return flattenRedditComments(rootChildren, episodeId, "");
      }
    } else {
      await res.body?.cancel().catch(() => {});
    }
  } catch {
    // Fall through to direct Reddit JSON
  }

  try {
    const jsonUrl = buildRedditPostJsonUrl(postId, link);
    const res = await fetchWithRetry(jsonUrl, "application/json", 5000, 1);
    if (res.ok) {
      const payload = await readJsonWithLimit(res) as Array<{ data?: { children?: unknown[] } }>;
      const postData = payload?.[0]?.data?.children?.[0] as { data?: { author?: unknown } } | undefined;
      const postAuthor = String(postData?.data?.author ?? "");
      const rootChildren = payload?.[1]?.data?.children;
      if (Array.isArray(rootChildren)) {
        return flattenRedditComments(rootChildren, episodeId, postAuthor);
      }
    } else {
      await res.body?.cancel().catch(() => {});
    }
  } catch {
    // Throw clean error below
  }

  throw new ProxyError("Comments failed to load. The story is still available.", 502);
}

Deno.serve(async (req: Request) => {
  const origin = req.headers.get("origin");
  if (origin && !isAllowedOrigin(origin)) {
    return jsonResponse({ error: "Origin not allowed." }, 403);
  }
  const cors = buildCorsHeaders(origin);

  if (req.method === "OPTIONS") {
    return new Response("ok", { headers: cors });
  }

  if (req.method !== "POST") {
    return jsonResponse({ error: "Method not allowed" }, 405, cors);
  }

  try {
    requireAuthenticatedUser(req);

    const body = await req.json();
    const action = String(body?.action ?? "");

    if (action === "episodes") {
      const channelId = String(body?.channelId ?? "").trim();
      const channelUrl = typeof body?.channelUrl === "string" ? body.channelUrl.trim() : "";

      if (DEFAULT_SUBREDDITS[channelId]) {
        const data = await withCache(`episodes:${channelId}`, EPISODES_CACHE_TTL_MS, () =>
          fetchRedditEpisodes(DEFAULT_SUBREDDITS[channelId], channelId),
        );
        return jsonResponse({ episodes: data.episodes }, 200, cors);
      }
      if (!channelUrl) {
        throw new ProxyError("Missing channel feed URL.", 400);
      }
      const data = await withCache(`episodes:${channelId}:${channelUrl}`, EPISODES_CACHE_TTL_MS, () =>
        fetchFeedByUrl(channelUrl, channelId),
      );
      return jsonResponse({ episodes: data.episodes }, 200, cors);
    }

    if (action === "story") {
      const episodeId = String(body?.episodeId ?? "").trim();
      const link = typeof body?.link === "string" ? body.link : undefined;
      const episode = await withCache(`story:${episodeId}`, STORY_CACHE_TTL_MS, () =>
        fetchRedditStory(episodeId, link),
      );
      return jsonResponse({ episode }, 200, cors);
    }

    if (action === "preview") {
      const rawUrl = String(body?.url ?? "").trim();
      const preview = await withCache(`preview:${rawUrl}`, EPISODES_CACHE_TTL_MS, async () => {
        const data = await fetchFeedByUrl(rawUrl, "preview");
        const items: PreviewItemDto[] = data.episodes.slice(0, 8).map((e) => ({
          title: e.title,
          author: e.author,
          minutes: e.minutes,
        }));
        return { name: data.name, url: data.url, items };
      });
      return jsonResponse(preview, 200, cors);
    }

    if (action === "comments") {
      const episodeId = String(body?.episodeId ?? "").trim();
      const link = typeof body?.link === "string" ? body.link : undefined;
      const comments = await withCache(`comments:${episodeId}`, STORY_CACHE_TTL_MS, () =>
        fetchRedditComments(episodeId, link),
      );
      return jsonResponse({ comments }, 200, cors);
    }

    return jsonResponse({ error: "Unknown proxy action." }, 400, cors);
  } catch (err) {
    if (err instanceof ProxyError) {
      return jsonResponse({ error: err.message }, err.status, cors);
    }
    return jsonResponse({ error: "Feed proxy request failed. Try again." }, 500, cors);
  }
});
