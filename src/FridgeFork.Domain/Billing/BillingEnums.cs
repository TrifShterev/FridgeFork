namespace FridgeFork.Domain.Billing;

/// <summary>Who runs the subscription. AppStore and GooglePlay are reserved for a later mobile app.</summary>
public enum PaymentProvider { Stripe, Fake, AppStore, GooglePlay }

public enum RenewalMode { AutoRenew, Prepaid }

/// <summary>Stored by name: Card, Klarna, SepaDebit, MobilePay, BankTransfer (Stripe: card, klarna, sepa_debit, mobilepay, bank_transfer).</summary>
public enum PaymentMethodType { Card, Klarna, SepaDebit, MobilePay, BankTransfer }

/// <summary>The paid plan level. Its own enum (not RoleLevel) so None/User/Admin cannot be stored by mistake.</summary>
public enum BillingTier { Pro, Premium, Business }

public enum BillingPeriod { Monthly, Yearly }

/// <summary>Trialing is a free trial WITH access (PendingStart is the old deferred start, without access).</summary>
public enum SubscriptionStatus { PendingStart, Active, CancelAtPeriodEnd, Ended, Withdrawn, Trialing }

public enum WithdrawalChannel { Account, PublicForm, AdminRecorded }

public enum WithdrawalStatus { Received, Refunded, NoPayment, Unmatched, Rejected }

public enum RefundKind { Withdrawal, ServiceDefect, Goodwill }

public enum RefundStatus { Pending, Succeeded, Failed }
