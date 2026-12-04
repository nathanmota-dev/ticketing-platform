# The edge of the API on Cloudflare's free plan: proxied DNS (TLS and CDN), cache rules and one rate limit rule by IP.
# Load balancing stays with Heroku's router (Cloudflare Load Balancing is paid). Mirrored locally by
# infra/local/nginx/nginx.conf.template. See Docs/borda.md.

locals {
  # Reads that are the same for every anonymous caller: event list and details, venue list and details (the seat
  # layout). Never the seat map (/tickets, changes in real time) nor /api/events/mine. The free plan has no regex
  # (`matches`), hence the starts_with/contains. Same paths as the cached location in nginx.conf.template.
  public_reads = join(" ", [
    "(http.request.uri.path in {\"/api/events\" \"/api/venues\"}",
    "or (starts_with(http.request.uri.path, \"/api/events/\") and not http.request.uri.path contains \"/tickets\" and http.request.uri.path ne \"/api/events/mine\")",
    "or starts_with(http.request.uri.path, \"/api/venues/\"))",
  ])

  # A logged-in caller never reads from nor writes to the cache (the API also answers them with private, no-store).
  anonymous_get = "http.request.method eq \"GET\" and not http.cookie contains \"ticketing.session=\""

  api = "starts_with(http.request.uri.path, \"/api/\")"
}

# ---- DNS and TLS ----

# Proxied: requests go through Cloudflare (TLS, cache, rate limit) before reaching Heroku.
resource "cloudflare_dns_record" "api" {
  zone_id = var.zone_id
  name    = var.api_hostname
  type    = "CNAME"
  content = var.origin_hostname
  proxied = true
  ttl     = 1 # automatic, required when proxied
  comment = "Ticketing API (Heroku) behind Cloudflare. Managed by Terraform (infra/terraform/edge)."
}

resource "cloudflare_zone_setting" "this" {
  for_each = {
    # Encrypted to the origin, without validating its certificate: "strict" needs a certificate for the custom
    # domain on Heroku (ACM). See Docs/borda.md.
    ssl              = "full"
    always_use_https = "on"
    min_tls_version  = "1.2"
  }

  zone_id    = var.zone_id
  setting_id = each.key
  value      = each.value
}

# ---- CDN ----

resource "cloudflare_ruleset" "cache" {
  zone_id     = var.zone_id
  name        = "ticketing-api-cache"
  description = "Caches the public reads of the API for the TTL the API sets (s-maxage)."
  kind        = "zone"
  phase       = "http_request_cache_settings"

  # The expressions don't overlap, so the order of the rules doesn't matter.
  rules = [
    {
      description = "Public reads: cache for the s-maxage the API sends (EdgeCache filter)"
      expression  = "${local.anonymous_get} and ${local.public_reads}"
      action      = "set_cache_settings"
      action_parameters = {
        cache = true
        # The API decides the TTL (10 s events, 60 s venues). A fixed TTL here would be at least 2 h on the free plan.
        edge_ttl    = { mode = "respect_origin" }
        browser_ttl = { mode = "respect_origin" }
      }
    },
    {
      description = "Everything else in the API (writes, logged-in reads, seat map, SSE): never cached"
      expression  = "${local.api} and not (${local.anonymous_get} and ${local.public_reads})"
      action      = "set_cache_settings"
      action_parameters = {
        cache = false
      }
    },
  ]
}

# ---- Rate limit by IP ----

resource "cloudflare_ruleset" "rate_limit" {
  zone_id     = var.zone_id
  name        = "ticketing-api-rate-limit"
  description = "Rate limit by IP in front of the API. The per-user limit on sensitive routes is the API's."
  kind        = "zone"
  phase       = "http_ratelimit"

  # The free plan allows one rule, counted by IP (with the data center), a 10 s period and a 10 s block.
  rules = [
    {
      description = "Too many requests from one IP to the API"
      expression  = local.api
      action      = "block"
      ratelimit = {
        characteristics     = ["ip.src", "cf.colo.id"]
        period              = 10
        requests_per_period = var.rate_limit_requests_per_period
        mitigation_timeout  = 10
      }
    },
  ]
}
