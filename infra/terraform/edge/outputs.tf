output "api_url" {
  description = "Base URL of the API through Cloudflare."
  value       = "https://${var.api_hostname}"
}
