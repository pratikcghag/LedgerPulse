variable "project_name" {
  type        = string
  default     = "ledgerpulse"
  description = "Short lowercase project identifier."
}

variable "environment" {
  type        = string
  default     = "prod"
  description = "Deployment environment (dev, staging, prod)."
}

variable "location" {
  type        = string
  default     = "eastus2"
  description = "Azure region for all resources."
}

variable "app_service_sku" {
  type        = string
  default     = "P1v3"
  description = "Linux App Service Plan SKU (supports staging slots)."
}

variable "sql_sku_name" {
  type        = string
  default     = "S1"
  description = "Azure SQL Database SKU."
}

variable "sql_admin_login" {
  type        = string
  default     = "ledgeradmin"
  description = "Azure SQL Server administrator username."
}

variable "sql_admin_password" {
  type        = string
  sensitive   = true
  description = "Azure SQL Server administrator password (supply via TF_VAR or Key Vault)."
}
