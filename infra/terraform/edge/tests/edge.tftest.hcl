# Checks the edge without a Cloudflare account: the provider is mocked, and every run is a plan.
#   infra/terraform/edge/check.sh   (or: terraform init -backend=false && terraform test)

mock_provider "cloudflare" {}

variables {
  zone_id         = "0123456789abcdef0123456789abcdef"
  api_hostname    = "api.example.com"
  origin_hostname = "example-1234.herokudns.com"
}

run "dns_goes_through_cloudflare" {
  command = plan

  assert {
    condition     = cloudflare_dns_record.api.proxied == true
    error_message = "The API record must be proxied, or requests skip TLS, cache and rate limit."
  }

  assert {
    condition     = cloudflare_dns_record.api.type == "CNAME" && cloudflare_dns_record.api.content == "example-1234.herokudns.com"
    error_message = "The API record must point to the Heroku origin."
  }

  assert {
    condition     = output.api_url == "https://api.example.com"
    error_message = "api_url must be the https URL of the API hostname."
  }
}

run "tls_is_always_on" {
  command = plan

  assert {
    condition     = cloudflare_zone_setting.this["ssl"].value == "full" && cloudflare_zone_setting.this["always_use_https"].value == "on"
    error_message = "Traffic must be encrypted to the origin and plain http redirected."
  }

  assert {
    condition     = cloudflare_zone_setting.this["min_tls_version"].value == "1.2"
    error_message = "TLS below 1.2 must be refused."
  }
}

run "cache_only_public_anonymous_reads" {
  command = plan

  assert {
    condition     = length(cloudflare_ruleset.cache.rules) == 2 && cloudflare_ruleset.cache.phase == "http_request_cache_settings"
    error_message = "The cache ruleset must have the cache rule and the bypass rule."
  }

  assert {
    condition = (
      cloudflare_ruleset.cache.rules[0].action_parameters.cache == true &&
      cloudflare_ruleset.cache.rules[0].action_parameters.edge_ttl.mode == "respect_origin"
    )
    error_message = "Public reads must be cached for the TTL the API sets (s-maxage), not a fixed one."
  }

  assert {
    condition = alltrue([
      strcontains(cloudflare_ruleset.cache.rules[0].expression, "http.request.method eq \"GET\""),
      strcontains(cloudflare_ruleset.cache.rules[0].expression, "not http.cookie contains \"ticketing.session=\""),
      strcontains(cloudflare_ruleset.cache.rules[0].expression, "not http.request.uri.path contains \"/tickets\""),
      strcontains(cloudflare_ruleset.cache.rules[0].expression, "http.request.uri.path ne \"/api/events/mine\""),
    ])
    error_message = "Only anonymous GETs may be cached, never the seat map (/tickets) nor /api/events/mine."
  }

  assert {
    condition     = !strcontains(cloudflare_ruleset.cache.rules[0].expression, " matches ")
    error_message = "Regex (matches) isn't available on the free plan."
  }

  assert {
    condition     = cloudflare_ruleset.cache.rules[1].action_parameters.cache == false
    error_message = "The rest of the API must never be cached."
  }
}

run "rate_limit_by_ip_within_the_free_plan" {
  command = plan

  assert {
    condition     = length(cloudflare_ruleset.rate_limit.rules) == 1 && cloudflare_ruleset.rate_limit.phase == "http_ratelimit"
    error_message = "The free plan allows a single rate limiting rule."
  }

  assert {
    condition = (
      cloudflare_ruleset.rate_limit.rules[0].ratelimit.characteristics == tolist(["ip.src", "cf.colo.id"]) &&
      cloudflare_ruleset.rate_limit.rules[0].ratelimit.period == 10 &&
      cloudflare_ruleset.rate_limit.rules[0].ratelimit.mitigation_timeout == 10
    )
    error_message = "The free plan counts by IP, with a 10 s period and a 10 s block."
  }

  assert {
    condition     = cloudflare_ruleset.rate_limit.rules[0].ratelimit.requests_per_period == 300 && cloudflare_ruleset.rate_limit.rules[0].action == "block"
    error_message = "By default an IP gets 300 requests per 10 s (30 r/s, as the local nginx)."
  }
}

run "rejects_an_invalid_zone_id" {
  command = plan

  variables {
    zone_id = "example.com"
  }

  expect_failures = [var.zone_id]
}

run "rejects_an_invalid_hostname" {
  command = plan

  variables {
    api_hostname = "https://api.example.com"
  }

  expect_failures = [var.api_hostname]
}

run "rejects_a_non_positive_rate_limit" {
  command = plan

  variables {
    rate_limit_requests_per_period = 0
  }

  expect_failures = [var.rate_limit_requests_per_period]
}
