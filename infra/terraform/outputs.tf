output "web_app_url" {
  description = "HTTPS URL of the LedgerPulse App Service."
  value       = "https://${azurerm_linux_web_app.web.default_hostname}"
}

output "staging_slot_url" {
  description = "HTTPS URL of the zero-downtime staging slot."
  value       = "https://${azurerm_linux_web_app_slot.staging.default_hostname}"
}

output "sql_server_fqdn" {
  description = "Fully qualified domain name of the Azure SQL Server."
  value       = azurerm_mssql_server.main.fully_qualified_domain_name
}
