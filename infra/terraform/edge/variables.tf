variable "zone_id" {
  description = "Id of the Cloudflare zone (the domain) the API is served under."
  type        = string

  validation {
    condition     = can(regex("^[0-9a-f]{32}$", var.zone_id))
    error_message = "zone_id is the 32 hex characters id of the zone (Cloudflare dashboard, zone overview)."
  }
}

variable "api_hostname" {
  description = "Public hostname of the API, inside the zone, such as api.example.com."
  type        = string

  validation {
    condition     = can(regex("^([a-z0-9]([a-z0-9-]*[a-z0-9])?\\.)+[a-z]{2,}$", var.api_hostname))
    error_message = "api_hostname must be a lowercase hostname, such as api.example.com."
  }
}

variable "origin_hostname" {
  description = "Where Cloudflare sends the requests: the DNS target Heroku gives for the custom domain (heroku domains:add), such as xyz.herokudns.com."
  type        = string

  validation {
    condition     = can(regex("^([a-z0-9]([a-z0-9-]*[a-z0-9])?\\.)+[a-z]{2,}$", var.origin_hostname))
    error_message = "origin_hostname must be a lowercase hostname, such as xyz.herokudns.com."
  }
}

variable "rate_limit_requests_per_period" {
  description = "Requests one IP may send to /api/ in 10 s before it's blocked for 10 s (the free plan's fixed period and timeout). The local nginx uses the same rate: 30 r/s."
  type        = number
  default     = 300

  validation {
    condition     = var.rate_limit_requests_per_period >= 1 && floor(var.rate_limit_requests_per_period) == var.rate_limit_requests_per_period
    error_message = "rate_limit_requests_per_period must be a positive whole number."
  }
}
