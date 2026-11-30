# Creates (or reuses) the FridgeFork Stripe catalogue: 2 products, 4 recurring prices, 2 one-time prepaid-year prices.
# Idempotent: prices are found by lookup key, products by metadata[ff_tier].
# Test mode (sandbox) by default; pass -Live to target live mode (needs a live key / login).
#   powershell -File docs/billing/stripe-setup.ps1
# Amounts mirror PlansOptions (src/FridgeFork.Application/Users/Plans.cs); keep them in sync.
param([switch]$Live)

$ErrorActionPreference = 'Stop'
$liveFlag = @(); if ($Live) { $liveFlag = @('--live') }
$taxCode = 'txcd_10103000'   # Software as a service (SaaS) - personal use

function Invoke-Stripe([string[]]$StripeArgs) {
    # The npm shim writes a hint to stderr; do not let that count as an error (the exit code decides).
    $ErrorActionPreference = 'Continue'
    $out = & stripe @StripeArgs @liveFlag 2>$null | Where-Object { $_ -notmatch 'claude-code-hint|Running in' }
    if ($LASTEXITCODE -ne 0) { throw "stripe $($StripeArgs -join ' ') failed: $out" }
    return ($out -join "`n") | ConvertFrom-Json
}

function Get-Product([string]$tier, [string]$name, [string]$description) {
    $found = Invoke-Stripe @('products', 'search', '--query', "metadata['ff_tier']:'$tier'")
    if ($found.data.Count -gt 0) { return $found.data[0] }
    return Invoke-Stripe @('products', 'create', '-d', "name=$name", '-d', "description=$description",
        '-d', "tax_code=$taxCode", '-d', "metadata[ff_tier]=$tier")
}

function Get-Price([string]$product, [string]$lookupKey, [int]$cents, [string]$interval) {
    $found = Invoke-Stripe @('prices', 'list', '-d', "lookup_keys[]=$lookupKey")
    if ($found.data.Count -gt 0) { return $found.data[0] }
    $priceArgs = @('prices', 'create', '-d', "product=$product", '-d', 'currency=eur', '-d', "unit_amount=$cents",
        '-d', 'tax_behavior=exclusive', '-d', "lookup_key=$lookupKey", '-d', "metadata[ff_plan]=$lookupKey")
    if ($interval) { $priceArgs += @('-d', "recurring[interval]=$interval") }
    return Invoke-Stripe $priceArgs
}

$pro = Get-Product 'pro' 'FridgeFork Pro' 'More recipe and menu spins, saved recipes, cookbooks and the meal planner.'
$premium = Get-Product 'premium' 'FridgeFork Premium' 'Everything in Pro plus SnapMyFridge and the highest limits.'

$prices = @(
    Get-Price $pro.id 'pro_monthly' 499 'month'
    Get-Price $pro.id 'pro_yearly' 5389 'year'
    Get-Price $premium.id 'premium_monthly' 9900 'month'
    Get-Price $premium.id 'premium_yearly' 106800 'year'
    Get-Price $pro.id 'pro_yearly_prepaid' 5389 $null          # MobilePay / bank transfer, mode=payment
    Get-Price $premium.id 'premium_yearly_prepaid' 106800 $null
)

"products: $($pro.id) (Pro), $($premium.id) (Premium)"
$prices | ForEach-Object { '{0,-24} {1}  {2,8} {3}' -f $_.lookup_key, $_.id, ($_.unit_amount / 100), ($(if ($_.recurring) { $_.recurring.interval } else { 'one-time' })) }
