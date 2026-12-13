# Local development: forwards Stripe TEST-mode webhooks to the API on http://localhost:5180.
# Authenticates with the test secret key in the API's user-secrets (Billing:Stripe:SecretKey), because
# `stripe listen` with the CLI login gets 403. The API verifies events with Billing:Stripe:WebhookSecret
# (also in user-secrets; it is the same `stripe listen --print-secret` value). Secrets are never printed.
#   powershell -File docs/billing/stripe-listen.ps1 [-Port 5180]
param([int]$Port = 5180)

$ErrorActionPreference = 'Continue'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
Set-Location $root

$line = dotnet user-secrets list --project src/FridgeFork.Api | Where-Object { $_ -like 'Billing:Stripe:SecretKey = *' }
if (-not $line) { Write-Error 'Billing:Stripe:SecretKey is not set in user-secrets (src/FridgeFork.Api).'; exit 1 }
$env:STRIPE_API_KEY = ($line -replace '^Billing:Stripe:SecretKey = ', '').Trim()

$events = @(
    'checkout.session.completed', 'checkout.session.async_payment_succeeded', 'checkout.session.async_payment_failed',
    'invoice.paid', 'invoice.payment_failed', 'customer.subscription.created', 'customer.subscription.updated',
    'customer.subscription.deleted', 'customer.subscription.trial_will_end',
    'payment_intent.succeeded', 'charge.refunded', 'refund.updated'
) -join ','

& stripe listen --events $events --forward-to "http://localhost:$Port/api/v1/billing/webhooks/stripe" 2>&1 |
    ForEach-Object { "$_" -replace 'whsec_[A-Za-z0-9]+', 'whsec_***' -replace '(sk|rk)_test_[A-Za-z0-9]+', '$1_test_***' }
