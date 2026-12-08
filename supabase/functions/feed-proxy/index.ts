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

  const host = url.hostname.toLowerCase();
  if (
    !host.includes(".") ||
    host === "localhost" ||
    host.endsWith(".local") ||
    host.endsWith(".internal") ||
    host === "0.0.0.0" ||
    host.startsWith("127.") ||
    host.startsWith("10.") ||
    host.startsWith("192.168.") ||
    host.startsWith("169.254.") ||
    /^172\.(1[6-9]|2\d|3[01])\./.test(host) ||
    host.startsWith("[::1]") ||
    host.startsWith("[fe80:") ||
    host.startsWith("[fc") ||
    host.startsWith("[fd")
  ) {
    throw new ProxyError("That feed URL cannot be fetched from the server.", 400);
  }

  return url;
}

async function fetchWithTimeout(url: string, accept: string, timeoutMs = FETCH_TIMEOUT_MS): Promise<Response> {
  const controller = new AbortController();
  const timer = setTimeout(() => controller.abort(), timeoutMs);
  try {
    return await fetch(url, {
      signal: controller.signal,
      headers: {
        "User-Agent": USER_AGENT,
        "Accept": accept,
      },
    });
  } catch (err) {
    if (err instanceof DOMException && err.name === "AbortError") {
      throw new ProxyError("The feed took too long to respond. Try again.", 504);
    }
    throw new ProxyError("Couldn't reach this feed right now. Try again.", 502);
  } finally {
    clearTimeout(timer);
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
    const res = await fetchWithTimeout(arcticUrl, "application/json", 8000);
    if (res.ok) {
      const payload = await res.json();
      const rows = payload?.data;
      if (Array.isArray(rows)) {
        const episodes = rows
          .map((p: Record<string, unknown>) => mapRedditPost(p, subreddit, channelId))
          .filter((e): e is EpisodeDto => e !== null && e.paragraphs.length > 0);
        if (episodes.length > 0) return { name: `r/${subreddit}`, episodes };
      }
    }
  } catch {
    // Fall through to direct Reddit JSON
  }

  try {
    const jsonUrl = `https://www.reddit.com/r/${encodeURIComponent(subreddit)}/hot.json?limit=18&raw_json=1`;
    const res = await fetchWithTimeout(jsonUrl, "application/json", 4000);
    if (res.ok) {
      const payload = await res.json();
      const children = payload?.data?.children;
      if (Array.isArray(children)) {
        const episodes = children
          .map((c: Record<string, unknown>) => mapRedditPost(c?.data as Record<string, unknown>, subreddit, channelId))
          .filter((e): e is EpisodeDto => e !== null);
        if (episodes.length > 0) return { name: `r/${subreddit}`, episodes };
      }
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

  const res = await fetchWithTimeout(
    parsedUrl.toString(),
    "application/rss+xml, application/atom+xml, application/xml, text/xml;q=0.9, */*;q=0.8",
  );
  if (!res.ok) {
    throw new ProxyError(`Couldn't load this feed (HTTP ${res.status}). Check the URL and try again.`, 502);
  }
  const xml = await res.text();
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

  const arcticUrl = `https://arctic-shift.photon-reddit.com/api/posts/ids?ids=${encodeURIComponent(postId)}`;
  const res = await fetchWithTimeout(arcticUrl, "application/json");
  if (!res.ok) {
    throw new ProxyError("Couldn't load this story. Try again.", 502);
  }
  const payload = await res.json();
  const p = payload?.data?.[0] as Record<string, unknown> | undefined;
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

  const arcticUrl = `https://arctic-shift.photon-reddit.com/api/comments/tree?link_id=${encodeURIComponent(postId)}&limit=60`;
  const res = await fetchWithTimeout(arcticUrl, "application/json");
  if (!res.ok) {
    throw new ProxyError("Comments failed to load. The story is still available.", 502);
  }
  const payload = await res.json();
  const rootChildren = payload?.data;
  if (!Array.isArray(rootChildren)) return [];
  return flattenRedditComments(rootChildren, episodeId, "");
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
        const data = await fetchRedditEpisodes(DEFAULT_SUBREDDITS[channelId], channelId);
        return jsonResponse({ episodes: data.episodes }, 200, cors);
      }
      if (!channelUrl) {
        throw new ProxyError("Missing channel feed URL.", 400);
      }
      const data = await fetchFeedByUrl(channelUrl, channelId);
      return jsonResponse({ episodes: data.episodes }, 200, cors);
    }

    if (action === "story") {
      const episodeId = String(body?.episodeId ?? "").trim();
      const link = typeof body?.link === "string" ? body.link : undefined;
      const episode = await fetchRedditStory(episodeId, link);
      return jsonResponse({ episode }, 200, cors);
    }

    if (action === "preview") {
      const rawUrl = String(body?.url ?? "");
      const data = await fetchFeedByUrl(rawUrl, "preview");
      const items: PreviewItemDto[] = data.episodes.slice(0, 8).map((e) => ({
        title: e.title,
        author: e.author,
        minutes: e.minutes,
      }));
      return jsonResponse({ name: data.name, url: data.url, items }, 200, cors);
    }

    if (action === "comments") {
      const episodeId = String(body?.episodeId ?? "").trim();
      const link = typeof body?.link === "string" ? body.link : undefined;
      const comments = await fetchRedditComments(episodeId, link);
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
