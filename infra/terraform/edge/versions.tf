terraform {
  # 1.7+ for mock_provider in `terraform test` (tests/), which runs without a Cloudflare account.
  required_version = ">= 1.7"

  required_providers {
    cloudflare = {
      source  = "cloudflare/cloudflare"
      version = "~> 5.0"
    }
  }
}

# The token comes from CLOUDFLARE_API_TOKEN (Zone: DNS, Zone Settings, Cache Rules and WAF edit on the zone).
provider "cloudflare" {}
