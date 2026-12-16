# Creates (or reuses) the FridgeFork Stripe catalogue (plans + pricing round, docs/plans-pricing-update-plan.md):
#   3 products (Pro, Premium, Business) and, per price region (eu = Europe, bg = Bulgaria):
#   Pro / Premium monthly + yearly (recurring) and yearly prepaid (one-time, MobilePay / bank transfer, mode=payment);
#   Business monthly + yearly per kitchen (recurring, quantity = kitchens). The onboarding fee is invoiced separately.
# Pro and Premium prices are VAT-INCLUSIVE (tax_behavior=inclusive): the buyer pays exactly the listed amount, Stripe Tax
# works the VAT out. Business prices are VAT-EXCLUSIVE (tax_behavior=exclusive; decision L of 2026-12-15): the listed price
# per kitchen is net and Stripe Tax adds the VAT where it applies (FI +25.5 %; EU company with a VAT id: reverse charge 0 %).
# Idempotent: prices are found by lookup key, products by metadata[ff_tier]. An existing price whose amount or interval
# differs from this list stops the script (Stripe prices are immutable: archive it and rerun). A business_* price that is
# still tax-inclusive (made before 2026-12-15) is replaced: Stripe cannot change tax_behavior, so a new exclusive price is
# created, the lookup key moves to it (transfer_lookup_key=true) and the old price is archived. Subscriptions already on
# an old price keep it until they are moved or end; the script lists them.
#
#   powershell -File docs/billing/stripe-setup.ps1                       # test mode (sandbox)
#   powershell -File docs/billing/stripe-setup.ps1 -ArchiveOld            # also deactivate the pre-2026-12 tax-exclusive prices
#   powershell -File docs/billing/stripe-setup.ps1 -ArchiveOld -CancelOldSubscriptions   # sandbox only: cancel subs on them
#   powershell -File docs/billing/stripe-setup.ps1 -Live                  # live mode (needs a live key / login)
#
# Auth: the Stripe CLI login, or $env:STRIPE_API_KEY (the CLI reads it).
# Amounts mirror Plans:Regions:* in src/FridgeFork.Api/appsettings.json; keep them in sync.
param([switch]$Live, [switch]$ArchiveOld, [switch]$CancelOldSubscriptions)

$ErrorActionPreference = 'Stop'
$liveFlag = @(); if ($Live) { $liveFlag = @('--live') }
if ($Live -and $CancelOldSubscriptions) { throw '-CancelOldSubscriptions is for the sandbox only.' }

function Invoke-Stripe([string[]]$StripeArgs) {
    # The npm shim writes a hint to stderr; do not let that count as an error (the exit code decides).
    $ErrorActionPreference = 'Continue'
    $out = & stripe @StripeArgs @liveFlag 2>$null | Where-Object { $_ -notmatch 'claude-code-hint|Running in' }
    if ($LASTEXITCODE -ne 0) { throw "stripe $($StripeArgs -join ' ') failed: $out" }
    # Destructive commands print a confirmation line before the JSON: start at the first JSON line.
    $lines = @($out); $start = 0
    while ($start -lt $lines.Count -and $lines[$start] -notmatch '^\s*[\{\[]') { $start++ }
    return ($lines[$start..($lines.Count - 1)] -join "`n") | ConvertFrom-Json
}

function Get-Product([string]$tier, [string]$name, [string]$description, [string]$taxCode) {
    $found = Invoke-Stripe @('products', 'search', '--query', "metadata['ff_tier']:'$tier'")
    if ($found.data.Count -gt 0) { return $found.data[0] }
    return Invoke-Stripe @('products', 'create', '-d', "name=$name", '-d', "description=$description",
        '-d', "tax_code=$taxCode", '-d', "metadata[ff_tier]=$tier")
}

# Business (B2B) prices are net; Pro and Premium (consumers) include VAT.
function Get-TaxBehavior([string]$lookupKey) {
    if ($lookupKey -like 'business_*') { return 'exclusive' }
    return 'inclusive'
}

function New-Price([string]$product, [string]$lookupKey, [int]$cents, [string]$interval, [string]$taxBehavior) {
    # transfer_lookup_key=true moves the key from an older price (the one being replaced) to the new one.
    $priceArgs = @('prices', 'create', '-d', "product=$product", '-d', 'currency=eur', '-d', "unit_amount=$cents",
        '-d', "tax_behavior=$taxBehavior", '-d', "lookup_key=$lookupKey", '-d', 'transfer_lookup_key=true',
        '-d', "metadata[ff_plan]=$lookupKey")
    if ($interval) { $priceArgs += @('-d', "recurring[interval]=$interval") }
    return Invoke-Stripe $priceArgs
}

function Get-Price([string]$product, [string]$lookupKey, [int]$cents, [string]$interval) {
    $expectedTax = Get-TaxBehavior $lookupKey
    $found = Invoke-Stripe @('prices', 'list', '-d', "lookup_keys[]=$lookupKey", '-d', 'active=true')
    if ($found.data.Count -gt 0) {
        $p = $found.data[0]
        $foundInterval = if ($p.recurring) { $p.recurring.interval } else { $null }
        if ($p.unit_amount -ne $cents -or $foundInterval -ne ($(if ($interval) { $interval } else { $null }))) {
            throw "Price $lookupKey ($($p.id)) is $($p.unit_amount) $($p.tax_behavior) $foundInterval, expected $cents $expectedTax $interval. Archive it and rerun."
        }
        if ($p.tax_behavior -eq $expectedTax) { return $p }
        if ($expectedTax -ne 'exclusive') {
            throw "Price $lookupKey ($($p.id)) is $($p.tax_behavior), expected $expectedTax. Archive it and rerun."
        }

        # A business_* price from before 2026-12-15 (tax-inclusive): Stripe cannot change tax_behavior, so create the
        # exclusive price (the lookup key moves to it) and archive the old one.
        $new = New-Price $product $lookupKey $cents $interval $expectedTax
        Invoke-Stripe @('prices', 'update', $p.id, '-d', 'active=false') | Out-Null
        Write-Host "replaced $lookupKey $($p.id) ($($p.tax_behavior), archived) with $($new.id) ($expectedTax)"
        foreach ($status in 'active', 'trialing', 'past_due', 'unpaid') {
            $subs = Invoke-Stripe @('subscriptions', 'list', '-d', "price=$($p.id)", '-d', "status=$status", '-d', 'limit=100')
            foreach ($s in $subs.data) {
                Write-Host "  subscription $($s.id) ($status) is still on the old tax-inclusive price $($p.id): move or cancel it"
            }
        }
        return $new
    }
    return New-Price $product $lookupKey $cents $interval $expectedTax
}

$pro = Get-Product 'pro' 'FridgeFork Pro' 'More spins, saved recipes, cookbooks, the meal planner and SnapMyFridge.' 'txcd_10103000'
$premium = Get-Product 'premium' 'FridgeFork Premium' 'Everything in Pro with the highest limits and printing of any recipe.' 'txcd_10103000'
$business = Get-Product 'business' 'FridgeFork Business' 'Per kitchen: unlimited limits and multi-kitchen management for food businesses.' 'txcd_10103001'

# lookup key, product, cents, interval ($null = one-time prepaid year)
$catalogue = @(
    @('pro_monthly_eu', $pro.id, 499, 'month'), @('pro_yearly_eu', $pro.id, 4999, 'year'), @('pro_yearly_prepaid_eu', $pro.id, 4999, $null),
    @('pro_monthly_bg', $pro.id, 299, 'month'), @('pro_yearly_bg', $pro.id, 2999, 'year'), @('pro_yearly_prepaid_bg', $pro.id, 2999, $null),
    @('premium_monthly_eu', $premium.id, 899, 'month'), @('premium_yearly_eu', $premium.id, 8999, 'year'), @('premium_yearly_prepaid_eu', $premium.id, 8999, $null),
    @('premium_monthly_bg', $premium.id, 599, 'month'), @('premium_yearly_bg', $premium.id, 5999, 'year'), @('premium_yearly_prepaid_bg', $premium.id, 5999, $null),
    @('business_monthly_eu', $business.id, 9999, 'month'), @('business_yearly_eu', $business.id, 99900, 'year'),
    @('business_monthly_bg', $business.id, 5999, 'month'), @('business_yearly_bg', $business.id, 59900, 'year')
)
$prices = $catalogue | ForEach-Object { Get-Price $_[1] $_[0] $_[2] $_[3] }

if ($ArchiveOld) {
    $oldKeys = 'pro_monthly', 'pro_yearly', 'premium_monthly', 'premium_yearly', 'pro_yearly_prepaid', 'premium_yearly_prepaid'
    foreach ($key in $oldKeys) {
        $old = Invoke-Stripe @('prices', 'list', '-d', "lookup_keys[]=$key")
        foreach ($p in $old.data) {
            if ($CancelOldSubscriptions) {
                foreach ($status in 'active', 'trialing', 'past_due', 'unpaid', 'incomplete') {
                    $subs = Invoke-Stripe @('subscriptions', 'list', '-d', "price=$($p.id)", '-d', "status=$status", '-d', 'limit=100')
                    foreach ($s in $subs.data) {
                        Invoke-Stripe @('subscriptions', 'cancel', $s.id, '--confirm') | Out-Null
                        "canceled sandbox subscription $($s.id) ($key)"
                    }
                }
            }
            if ($p.active) {
                Invoke-Stripe @('prices', 'update', $p.id, '-d', 'active=false', '-d', 'lookup_key=') | Out-Null
                "archived old price $key $($p.id)"
            }
        }
    }
}

"products: $($pro.id) (Pro), $($premium.id) (Premium), $($business.id) (Business)"
$prices | ForEach-Object { '{0,-28} {1}  {2,8} {3,-8} {4}' -f $_.lookup_key, $_.id, ($_.unit_amount / 100), ($(if ($_.recurring) { $_.recurring.interval } else { 'one-time' })), $_.tax_behavior }
