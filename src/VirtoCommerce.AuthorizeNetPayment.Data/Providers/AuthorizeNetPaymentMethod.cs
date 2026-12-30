using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Newtonsoft.Json;
using VirtoCommerce.AuthorizeNetPayment.Core;
using VirtoCommerce.AuthorizeNetPayment.Core.Models;
using VirtoCommerce.AuthorizeNetPayment.Core.Services;
using VirtoCommerce.AuthorizeNetPayment.Data.Extensions;
using VirtoCommerce.AuthorizeNetPayment.Data.Services;
using VirtoCommerce.CoreModule.Core.Common;
using VirtoCommerce.OrdersModule.Core.Model;
using VirtoCommerce.PaymentModule.Core.Model;
using VirtoCommerce.PaymentModule.Core.Model.StoredCredentials;
using VirtoCommerce.PaymentModule.Model.Requests;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.Platform.Core.Settings;

namespace VirtoCommerce.AuthorizeNetPayment.Data.Providers
{
    /// <summary>
    /// Authorize.Net payment method. For stored credentials it only talks to Authorize.Net: it saves cards in the Customer
    /// Information Manager and returns them, and charges the saved card it is given. It never reads or writes the
    /// platform's saved cards; IStoredPaymentMethodManager of the Payment module does that for its callers.
    /// </summary>
    public class AuthorizeNetPaymentMethod : PaymentMethod, ISupportCaptureFlow, ISupportRefundFlow, ISupportStoredCredentialFlow
    {
        private readonly IAuthorizeNetClient _authorizeNetClient;
        private readonly IAuthorizeNetCheckoutService _authorizeNetCheckoutService;
        private readonly ILogger<AuthorizeNetPaymentMethod> _logger;
        private readonly AuthorizeNetPaymentMethodOptions _options;

        public AuthorizeNetPaymentMethod(
            IAuthorizeNetClient authorizeNetClient,
            IAuthorizeNetCheckoutService authorizeNetCheckoutService,
            IOptions<AuthorizeNetPaymentMethodOptions> options,
            ILogger<AuthorizeNetPaymentMethod> logger)
            : base(nameof(AuthorizeNetPaymentMethod))
        {
            _options = options?.Value ?? new AuthorizeNetPaymentMethodOptions();
            _authorizeNetClient = authorizeNetClient;
            _authorizeNetCheckoutService = authorizeNetCheckoutService;
            _logger = logger;
        }

        [Obsolete("Use the constructor with ILogger: without it, failures of saved-card operations aren't logged.", DiagnosticId = "VC0015", UrlFormat = "https://docs.virtocommerce.org/products/products-virto3-versions")]
        public AuthorizeNetPaymentMethod(
            IAuthorizeNetClient authorizeNetClient,
            IAuthorizeNetCheckoutService authorizeNetCheckoutService,
            IOptions<AuthorizeNetPaymentMethodOptions> options)
            : this(authorizeNetClient, authorizeNetCheckoutService, options, NullLogger<AuthorizeNetPaymentMethod>.Instance)
        {
        }

        public override PaymentMethodGroupType PaymentMethodGroupType => PaymentMethodGroupType.Alternative;

        public override PaymentMethodType PaymentMethodType => PaymentMethodType.PreparedForm;

        public override bool AllowCartPayment => true;

        private string ApiLogin => _options.ApiLogin;

        private string TransactionKey => _options.TxnKey;

        private bool IsLiveMode
        {
            get
            {
                var mode = Settings.GetValue<string>(ModuleConstants.Settings.General.Mode);
                return mode != ModuleConstants.Test;
            }
        }

        private string AcceptJsPath
        {
            get
            {
                var result = IsLiveMode
                    ? Settings.GetValue<string>(ModuleConstants.Settings.General.AcceptJSProdPath)
                    : Settings.GetValue<string>(ModuleConstants.Settings.General.AcceptJSTestPath);

                return result;
            }
        }

        private string PaymentActionType => Settings.GetValue<string>(ModuleConstants.Settings.General.PaymentActionType);

        private string ProcessPaymentAction => Settings.GetValue<string>(ModuleConstants.Settings.General.ProcessPaymentAction);


        public override async Task<ProcessPaymentRequestResult> ProcessPaymentAsync(ProcessPaymentRequest request, CancellationToken cancellationToken = default)
        {
            var tokenRequest = new AuthorizeNetTokenRequest
            {
                IsLiveMode = IsLiveMode,
                ApiLogin = ApiLogin,
                TransactionKey = TransactionKey,
            };

            var clientKeyResult = await _authorizeNetClient.GetPublicClientKeyAsync(tokenRequest);

            var userIp = request.Parameters != null ? request.Parameters["True-Client-IP"] : string.Empty;

            var formContext = new AuthorizeNetCheckoutFormContext
            {
                ClientKey = clientKeyResult.ClientKey,
                ApiLogin = ApiLogin,
                FormAction = ProcessPaymentAction,
                AcceptJsPath = AcceptJsPath,
                OrderId = request.OrderId,
                UserIp = userIp,
            };

            var formContentResult = _authorizeNetCheckoutService.GetCheckoutForm(formContext);

            var result = new ProcessPaymentRequestResult
            {
                IsSuccess = true,
                NewPaymentStatus = PaymentStatus.Pending,
                HtmlForm = formContentResult.FormContent,
                PublicParameters = new()
                {
                    { "acceptJsPath", AcceptJsPath },
                    { "apiLogin", ApiLogin },
                    { "clientKey", clientKeyResult.ClientKey },
                }
            };

            if (request.GetPayment() is { } payment)
            {
                payment.PaymentStatus = PaymentStatus.Pending;
                payment.Status = payment.PaymentStatus.ToString();
            }

            return result;
        }

        public override async Task<PostProcessPaymentRequestResult> PostProcessPaymentAsync(PostProcessPaymentRequest request, CancellationToken cancellationToken = default)
        {
            if (request.StoredPaymentMethod != null)
            {
                return await PayWithStoredPaymentMethodAsync(request);
            }

            var dataDescriptor = request.Parameters.Get(ModuleConstants.DataDescriptorParamName);
            var dataValue = request.Parameters.Get(ModuleConstants.DataValueParamName);

            if ((dataDescriptor == null || dataValue == null) && request.Parameters["CreditCard"] == null)
            {
                return new PostProcessPaymentRequestResult
                {
                    ErrorMessage = "No valid Authorize.NET response present.",
                };
            }

            var payment = request.GetPayment();
            var order = request.GetOrder();

            AuthorizeNetCreditCard creditCard = null;
            if (request.Parameters["CreditCard"] != null)
            {
                var proxyEndpointUrl = request.Parameters["ProxyEndpointUrl"];
                var proxyHttpClientName = request.Parameters["ProxyHttpClientName"];

                if (!IsProxyAllowed(proxyEndpointUrl, proxyHttpClientName))
                {
                    return new PostProcessPaymentRequestResult
                    {
                        ErrorMessage = "The card transaction proxy is not allowed. Check the Payments:AuthorizeNet:AllowedProxyEndpoints and Payments:AuthorizeNet:AllowedProxyHttpClientNames configuration.",
                    };
                }

                var tokenizedCard = JsonConvert.DeserializeObject<dynamic>(request.Parameters["CreditCard"]);
                creditCard = new AuthorizeNetCreditCard
                {
                    CardCode = tokenizedCard.Cvv,
                    CardNumber = tokenizedCard.CardNumber,
                    CardExpiration = tokenizedCard.CardExpiration,
                    ProxyEndpointUrl = proxyEndpointUrl,
                    ProxyHttpClientName = proxyHttpClientName,
                };
            }

            var transactionRequest = new AuthorizeNetCreateTransactionRequest
            {
                IsLiveMode = IsLiveMode,
                ApiLogin = ApiLogin,
                TransactionKey = TransactionKey,
                PaymentActionType = PaymentActionType,
                DataDescriptor = dataDescriptor,
                DataValue = dataValue,
                Amount = payment.Sum,
                CurrencyCode = payment.Currency,
                OrderId = order.Id,
                OrderNumber = order.Number,
                CreditCard = creditCard,
                BillTo = GetBillTo(payment, order),
            };

            // The card is saved for the user who pays, who may be a colleague of the order's customer.
            var cardOwnerId = request.StoredCredentialCustomerId;
            var storeForFutureUse = request.StoreForFutureUse && !string.IsNullOrEmpty(cardOwnerId);
            if (storeForFutureUse)
            {
                transactionRequest.ProcessingOptions = new AuthorizeNetProcessingOptions
                {
                    IsFirstRecurringPayment = request.StoredCredentialUsage == StoredCredentialUsage.Recurring,
                    IsFirstSubsequentAuth = request.StoredCredentialUsage == StoredCredentialUsage.Unscheduled,
                };
            }

            var transactionResult = await _authorizeNetClient.CreateTransactionAsync(transactionRequest);
            var result = ProcessCreateTransactionResult(transactionResult, payment, order);

            if (result.IsSuccess && storeForFutureUse)
            {
                result.StoredPaymentMethod = await CreateCardFromTransactionAsync(transactionResult, order, payment, request.StoredCredentialUsage, cardOwnerId);
            }

            return result;
        }

        public override Task<ValidatePostProcessRequestResult> ValidatePostProcessRequestAsync(NameValueCollection queryString, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new ValidatePostProcessRequestResult
            {
                IsSuccess = true,
            });
        }

        /// <summary>
        /// A tokenized card transaction is sent only to a proxy endpoint and with an HTTP client that the server configuration allows,
        /// never to values that come from the payment request alone.
        /// </summary>
        protected virtual bool IsProxyAllowed(string proxyEndpointUrl, string proxyHttpClientName)
        {
            return Services.ProxyEndpointPolicy.IsHttpClientAllowed(proxyHttpClientName, _options.AllowedProxyHttpClientNames)
                && Services.ProxyEndpointPolicy.IsEndpointAllowed(proxyEndpointUrl, _options.AllowedProxyEndpoints);
        }

        public override async Task<CapturePaymentRequestResult> CaptureProcessPaymentAsync(CapturePaymentRequest request, CancellationToken cancellationToken = default)
        {
            var payment = request.GetPayment();

            var transactionRequest = new AuthorizeNetCaptureTransactionRequest
            {
                IsLiveMode = IsLiveMode,
                ApiLogin = ApiLogin,
                TransactionKey = TransactionKey,
                TransactionAmount = request.CaptureAmount ?? payment.Sum,
                TransactionId = payment.OuterId,
            };

            var captureResult = await _authorizeNetClient.CaptureTransactionAsync(transactionRequest);

            var result = new CapturePaymentRequestResult();

            if (captureResult.TransactionResponse == TransactionResponse.Approved)
            {
                result.IsSuccess = true;
                result.OuterId = captureResult.TransactionId;
                result.NewPaymentStatus = payment.PaymentStatus = PaymentStatus.Paid;
                payment.Status = payment.PaymentStatus.ToString();
                payment.IsApproved = true;
                payment.CapturedDate = DateTime.UtcNow;
            }
            else
            {
                throw new InvalidOperationException($"{captureResult.TransactionResponse} ({captureResult.TransactionMessage.Code}:{captureResult.TransactionMessage.Description})");
            }

            return result;
        }

        public override async Task<RefundPaymentRequestResult> RefundProcessPaymentAsync(RefundPaymentRequest request, CancellationToken cancellationToken = default)
        {
            var payment = request.GetPayment();

            if (payment.IsApproved && payment.PaymentStatus is not (PaymentStatus.Paid or PaymentStatus.PartiallyRefunded))
            {
                throw new InvalidOperationException("Only settled payments can be refunded");
            }

            if (string.IsNullOrEmpty(payment.OuterId))
            {
                throw new InvalidOperationException("Transaction ID is empty.");
            }

            var transactionDetailsRequest = new AuthorizeNetTransactionRequest
            {
                IsLiveMode = IsLiveMode,
                ApiLogin = ApiLogin,
                TransactionKey = TransactionKey,
                TransactionId = payment.OuterId,
            };

            var transactionDetails = await _authorizeNetClient.GetTransactionDetailsAsync(transactionDetailsRequest);

            var capturedAmount = GetCapturedAmount(payment, transactionDetails);
            var refundableAmount = capturedAmount - GetRefundedAmount(request, payment, transactionDetails.IsSettled);
            var refundAmount = request.AmountToRefund > 0 ? RoundAmount(request.AmountToRefund) : refundableAmount;

            if (refundableAmount <= 0 || refundAmount > refundableAmount)
            {
                return new RefundPaymentRequestResult
                {
                    ErrorMessage = string.Format(CultureInfo.InvariantCulture, "The refund exceeds the amount that can still be refunded: {0:0.00}.", Math.Max(refundableAmount, 0m)),
                };
            }

            if (transactionDetails.IsSettled)
            {
                return await RefundSettledTransactionAsync(payment, transactionDetails.PaymentData, refundAmount, isFullyRefunded: refundAmount == refundableAmount);
            }

            if (refundAmount < capturedAmount)
            {
                // An unsettled transaction can only be voided as a whole.
                return new RefundPaymentRequestResult
                {
                    ErrorMessage = "A partial refund is possible once the transaction has settled. Void the payment to cancel it in full.",
                };
            }

            return await VoidUnsettledTransactionAsync(request, payment, cancellationToken);
        }

        private async Task<RefundPaymentRequestResult> RefundSettledTransactionAsync(PaymentIn payment, string paymentData, decimal refundAmount, bool isFullyRefunded)
        {
            var transactionRequest = new AuthorizeNetRefundTransactionRequest
            {
                IsLiveMode = IsLiveMode,
                ApiLogin = ApiLogin,
                TransactionKey = TransactionKey,
                TransactionId = payment.OuterId,
                TransactionAmount = refundAmount,
                PaymentData = paymentData,
            };

            var refundTransactionResult = await _authorizeNetClient.RefundTransactionAsync(transactionRequest);

            if (refundTransactionResult.TransactionResponse != TransactionResponse.Approved)
            {
                return new RefundPaymentRequestResult { ErrorMessage = refundTransactionResult.TransactionMessage?.Description };
            }

            payment.PaymentStatus = isFullyRefunded ? PaymentStatus.Refunded : PaymentStatus.PartiallyRefunded;
            payment.Status = payment.PaymentStatus.ToString();

            if (isFullyRefunded)
            {
                payment.VoidedDate = DateTime.UtcNow;
            }

            return new RefundPaymentRequestResult
            {
                IsSuccess = true,
                OuterId = refundTransactionResult.TransactionId,
                NewRefundStatus = RefundStatus.Processed,
                NewPaymentStatus = payment.PaymentStatus,
            };
        }

        private async Task<RefundPaymentRequestResult> VoidUnsettledTransactionAsync(RefundPaymentRequest request, PaymentIn payment, CancellationToken cancellationToken)
        {
            var order = request.GetOrder();
            var voidRequest = new VoidPaymentRequest
            {
                PaymentId = payment.Id,
                Payment = payment,
                OrderId = order.Id,
                Order = order,
            };

            var voidResult = await VoidProcessPaymentAsync(voidRequest, cancellationToken);

            return new RefundPaymentRequestResult
            {
                IsSuccess = voidResult.IsSuccess,
                // A void keeps the ID of the transaction it cancels.
                OuterId = voidResult.IsSuccess ? payment.OuterId : null,
                NewRefundStatus = voidResult.IsSuccess ? RefundStatus.Processed : RefundStatus.Pending,
                NewPaymentStatus = voidResult.NewPaymentStatus,
                ErrorMessage = voidResult.ErrorMessage,
            };
        }

        /// <summary>
        /// The captured amount: the sum of the processed capture documents, or the whole payment when it has no documents
        /// (a sale, or a capture made without a document). When there are documents but none is processed, a capture may have
        /// been recorded wrong, so the amount Authorize.Net settled limits the payment's.
        /// </summary>
        private static decimal GetCapturedAmount(PaymentIn payment, AuthorizeNetTransactionResult transactionDetails)
        {
            if (payment.Captures.IsNullOrEmpty())
            {
                return RoundAmount(payment.Sum);
            }

            var captures = payment.Captures.Where(x => x.Status == nameof(CaptureStatus.Processed)).ToList();
            if (captures.Count > 0)
            {
                return RoundAmount(captures.Sum(x => x.Amount));
            }

            return RoundAmount(transactionDetails.SettleAmount > 0 ? Math.Min(transactionDetails.SettleAmount.Value, payment.Sum) : payment.Sum);
        }

        /// <summary>
        /// The amount already returned. Once the transaction has settled, another refund that is still pending counts too:
        /// it may have been paid without its result being recorded. Before that, Authorize.Net can't have refunded anything.
        /// </summary>
        private static decimal GetRefundedAmount(RefundPaymentRequest request, PaymentIn payment, bool isSettled)
        {
            if (payment.Refunds.IsNullOrEmpty())
            {
                return 0m;
            }

            var refunded = payment.Refunds.Where(x => x.Status == nameof(RefundStatus.Processed)).Sum(x => x.Amount);
            if (isSettled)
            {
                var pending = payment.Refunds.Where(x => x.Status == nameof(RefundStatus.Pending)).ToList();
                var current = FindCurrentRefund(request, pending);
                refunded += pending.Where(x => !ReferenceEquals(x, current)).Sum(x => x.Amount);
            }

            return RoundAmount(refunded);
        }

        /// <summary>
        /// The document of the refund being processed, which the Orders module creates before it calls the payment method.
        /// A refund of everything that is left (no amount) has none.
        /// </summary>
        private static Refund FindCurrentRefund(RefundPaymentRequest request, IList<Refund> pendingRefunds)
        {
            var transactionId = request.Parameters?[nameof(Refund.TransactionId)];

            return pendingRefunds.LastOrDefault(x =>
                RoundAmount(x.Amount) == RoundAmount(request.AmountToRefund) &&
                (transactionId == null || transactionId == (x.TransactionId ?? string.Empty)));
        }

        /// <summary>Payment sums can carry fractions of a cent, but a refund is entered and paid in cents.</summary>
        private static decimal RoundAmount(decimal amount) => Math.Round(amount, ModuleConstants.AmountDecimals, MidpointRounding.AwayFromZero);

        public override async Task<VoidPaymentRequestResult> VoidProcessPaymentAsync(VoidPaymentRequest request, CancellationToken cancellationToken = default)
        {
            var payment = request.GetPayment();

            if (payment.PaymentStatus != PaymentStatus.Authorized && payment.PaymentStatus != PaymentStatus.Paid)
            {
                throw new InvalidOperationException("Only authorized payments can be voided");
            }

            var transactionRequest = new AuthorizeNetVoidTransactionRequest
            {
                IsLiveMode = IsLiveMode,
                ApiLogin = ApiLogin,
                TransactionKey = TransactionKey,
                TransactionId = payment.OuterId,
            };

            var voidTransactionResult = await _authorizeNetClient.VoidTransactionAsync(transactionRequest);

            var result = new VoidPaymentRequestResult();

            if (voidTransactionResult.TransactionResponse == TransactionResponse.Approved)
            {
                result.IsSuccess = true;
                result.NewPaymentStatus = payment.PaymentStatus = PaymentStatus.Voided;

                payment.IsCancelled = true;
                payment.Status = PaymentStatus.Voided.ToString();
                payment.VoidedDate = payment.CancelledDate = DateTime.UtcNow;
            }
            else
            {
                result.ErrorMessage = voidTransactionResult.TransactionMessage?.Description;
            }

            return result;
        }


        #region Stored credentials (card on file)

        /// <summary>
        /// Saves a card without a payment, from an Accept.js nonce in <see cref="PaymentRequestBase.Parameters"/>
        /// (<c>dataDescriptor</c>, <c>dataValue</c>), optionally verified with a $0 authorization. The verification needs the
        /// card's billing address (<c>billingAddress</c> and <c>billingZip</c>, plus optional name, city, state and country).
        /// </summary>
        public override async Task<StorePaymentMethodRequestResult> StorePaymentMethodAsync(StorePaymentMethodRequest request, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);

            var dataDescriptor = request.Parameters?.Get(ModuleConstants.DataDescriptorParamName);
            var dataValue = request.Parameters?.Get(ModuleConstants.DataValueParamName);
            if (string.IsNullOrEmpty(dataDescriptor) || string.IsNullOrEmpty(dataValue) || string.IsNullOrEmpty(request.CustomerId))
            {
                return new StorePaymentMethodRequestResult
                {
                    Outcome = ChargeOutcome.HardDecline,
                    ErrorMessage = "Enter the card details again.",
                    RawMessage = "The Accept.js payment nonce or the customer is missing.",
                };
            }

            var billTo = GetBillingAddress(request.Parameters);
            if (request.Verify && !billTo.HasAvsData)
            {
                return new StorePaymentMethodRequestResult
                {
                    Outcome = ChargeOutcome.HardDecline,
                    ErrorMessage = "Enter the billing address of the card.",
                    RawMessage = "Verifying a card needs its billing street address and ZIP code.",
                };
            }

            // The Accept.js nonce works once, so the card goes straight into the customer's existing profile when there is one,
            // found by the merchant customer ID derived from the user ID (no retry after a "duplicate profile" answer).
            var merchantCustomerId = GetMerchantCustomerId(request.CustomerId);
            var (customerProfileId, lookupFailure) = await FindCustomerProfileAsync(request, merchantCustomerId);
            if (lookupFailure != null)
            {
                return lookupFailure;
            }

            var profileRequest = new AuthorizeNetCustomerProfileRequest
            {
                IsLiveMode = IsLiveMode,
                ApiLogin = ApiLogin,
                TransactionKey = TransactionKey,
                CustomerProfileId = customerProfileId,
                MerchantCustomerId = merchantCustomerId,
                Description = GetProfileDescription(request.CustomerId),
                DataDescriptor = dataDescriptor,
                DataValue = dataValue,
                BillTo = billTo,
                ValidationMode = request.Verify ? "liveMode" : "none",
            };

            var profileResult = await _authorizeNetClient.CreateCustomerProfileAsync(profileRequest);

            var reference = new AuthorizeNetProfileReference
            {
                CustomerProfileId = profileResult.CustomerProfileId ?? profileRequest.CustomerProfileId,
                CustomerPaymentProfileId = profileResult.CustomerPaymentProfileId ?? (profileResult.IsDuplicate && !string.IsNullOrEmpty(profileRequest.CustomerProfileId) ? profileResult.DuplicateId : null),
            };

            if (!profileResult.IsSuccess && !(profileResult.IsDuplicate && !string.IsNullOrEmpty(reference.CustomerPaymentProfileId)))
            {
                _logger.LogWarning(
                    "Authorize.Net did not save a card for customer {CustomerId} (profile {CustomerProfileId}): validation {ValidationResponseCode}/{ValidationReasonCode} {ValidationReasonText}; errors: {Errors}",
                    request.CustomerId,
                    profileRequest.CustomerProfileId,
                    profileResult.ValidationResponseCode,
                    profileResult.ValidationReasonCode,
                    profileResult.ValidationReasonText,
                    string.Join("; ", (profileResult.Errors ?? []).Select(x => $"{x.Code} {x.Description}")));

                return GetStoreFailure(profileResult);
            }

            // A card already in the profile comes back with its existing payment profile ID; the caller recognizes it as the same card.
            var card = AbstractTypeFactory<StoredPaymentMethod>.TryCreateInstance();
            card.StoreId = request.StoreId;
            card.CustomerId = request.CustomerId;
            card.OrganizationId = request.OrganizationId;
            card.PaymentMethodCode = Code;
            card.ProviderCustomerRef = reference.CustomerProfileId;
            card.Token = reference.CustomerPaymentProfileId;
            card.Usage = request.Usage;
            card.ConsentId = request.ConsentId;
            await TryFillCardDetailsAsync(card, null);

            return new StorePaymentMethodRequestResult { IsSuccess = true, Outcome = ChargeOutcome.Succeeded, StoredPaymentMethod = card };
        }

        /// <summary>
        /// Charges a saved card without the customer present, as a merchant-initiated transaction of the stored credential framework.
        /// A repeated call with the same idempotency key returns the original transaction instead of charging again.
        /// </summary>
        public override async Task<ProcessStoredPaymentRequestResult> ProcessStoredPaymentAsync(ProcessStoredPaymentRequest request, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);

            var card = request.StoredPaymentMethod;
            if (card == null || string.IsNullOrEmpty(card.ProviderCustomerRef) || string.IsNullOrEmpty(card.Token))
            {
                return new ProcessStoredPaymentRequestResult
                {
                    Outcome = ChargeOutcome.HardDecline,
                    ErrorMessage = "This saved card can't be charged.",
                    RawMessage = "The stored payment method has no Authorize.Net customer or payment profile.",
                };
            }

            var order = request.Order as CustomerOrder;
            var transactionRequest = new AuthorizeNetCreateTransactionRequest
            {
                IsLiveMode = IsLiveMode,
                ApiLogin = ApiLogin,
                TransactionKey = TransactionKey,
                PaymentActionType = request.CaptureMode == StoredPaymentCaptureMode.AuthorizeAndCapture ? ModuleConstants.Sale : ModuleConstants.AuthCapture,
                Amount = request.Amount,
                CurrencyCode = request.Currency,
                OrderId = request.OrderId,
                OrderNumber = order?.Number,
                InvoiceNumber = GetInvoiceNumber(request.IdempotencyKey, request.OrderId),
                DuplicateWindowSeconds = string.IsNullOrEmpty(request.IdempotencyKey) ? null : ModuleConstants.StoredPaymentDuplicateWindowSeconds,
                Profile = new AuthorizeNetProfileReference { CustomerProfileId = card.ProviderCustomerRef, CustomerPaymentProfileId = card.Token },
                ProcessingOptions = new AuthorizeNetProcessingOptions { IsSubsequentAuth = true, IsStoredCredentials = true },
                SubsequentAuthInformation = new AuthorizeNetSubsequentAuthInformation
                {
                    OriginalNetworkTransactionId = card.NetworkTransactionId,
                    Reason = GetSubsequentAuthReason(request.Reason),
                },
            };

            var (transactionResult, failure) = await SendStoredPaymentAsync(transactionRequest);
            if (failure != null)
            {
                return failure;
            }

            // Transaction details (the original of a duplicate) carry a status instead of a response of their own.
            var outcome = transactionResult.TransactionStatus != null
                ? AuthorizeNetChargeOutcomeMapper.GetOutcomeByStatus(transactionResult)
                : AuthorizeNetChargeOutcomeMapper.GetOutcome(transactionResult);

            var result = new ProcessStoredPaymentRequestResult
            {
                IsSuccess = outcome == ChargeOutcome.Succeeded,
                Outcome = outcome,
                TransactionId = transactionResult.TransactionId,
                NetworkTransactionId = transactionResult.NetworkTransactionId,
                AuthorizationCode = transactionResult.AuthCode,
                Amount = outcome == ChargeOutcome.Succeeded ? transactionResult.AuthAmount ?? request.Amount : null,
                RawCode = transactionResult.ReasonCode ?? transactionResult.TransactionResponseCode,
                RawMessage = transactionResult.TransactionMessage.Description,
                RetryAfter = AuthorizeNetChargeOutcomeMapper.GetRetryAfter(transactionResult, outcome),
            };

            if (outcome == ChargeOutcome.Succeeded)
            {
                result.NewPaymentStatus = request.CaptureMode == StoredPaymentCaptureMode.AuthorizeAndCapture ? PaymentStatus.Paid : PaymentStatus.Authorized;

                if (request.Reason == MerchantInitiatedReason.Reauthorization)
                {
                    await VoidReplacedAuthorizationAsync(request.Payment as PaymentIn, transactionResult.TransactionId);
                }
            }
            else
            {
                result.ErrorMessage = GetCustomerMessage(outcome);

                if (AuthorizeNetChargeOutcomeMapper.IsMerchantFilterDecline(transactionResult))
                {
                    _logger.LogWarning("Authorize.Net rejected a stored card charge for order {OrderId} with reason {ReasonCode}: the merchant's AVS, card code or fraud filters must allow transactions without a card code (result \"P\").",
                        request.OrderId, transactionResult.ReasonCode);
                }
            }

            return result;
        }

        /// <summary>
        /// Sends the charge. When the same charge was already sent (a replay after a crash or a timeout), returns the original
        /// transaction. When that one can't be read, the charge may have succeeded: it is a provider error to retry with the
        /// same idempotency key, never a decline of the card.
        /// </summary>
        private async Task<(AuthorizeNetTransactionResult Transaction, ProcessStoredPaymentRequestResult Failure)> SendStoredPaymentAsync(AuthorizeNetCreateTransactionRequest transactionRequest)
        {
            string originalTransactionId = null;
            try
            {
                var transactionResult = await _authorizeNetClient.CreateTransactionAsync(transactionRequest);
                if (!transactionResult.IsDuplicate || string.IsNullOrEmpty(transactionResult.TransactionId))
                {
                    return (transactionResult, null);
                }

                originalTransactionId = transactionResult.TransactionId;
                var original = await GetTransactionDetailsAsync(originalTransactionId);
                if (!string.IsNullOrEmpty(original.TransactionStatus))
                {
                    return (original, null);
                }

                _logger.LogError("Authorize.Net could not find the original transaction {TransactionId} of a repeated charge for order {OrderId}: {Reason}",
                    originalTransactionId, transactionRequest.OrderId, original.TransactionMessage.Description);
                return (null, CreateProviderError(originalTransactionId, original.ReasonCode, original.TransactionMessage.Description));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Authorize.Net stored card charge failed for order {OrderId}", transactionRequest.OrderId);
                return (null, CreateProviderError(originalTransactionId, rawCode: null, ex.Message));
            }
        }

        private static ProcessStoredPaymentRequestResult CreateProviderError(string transactionId, string rawCode, string rawMessage)
        {
            return new ProcessStoredPaymentRequestResult
            {
                Outcome = ChargeOutcome.ProviderError,
                TransactionId = transactionId,
                ErrorMessage = "The payment provider is not available. Please try again later.",
                RawCode = rawCode,
                RawMessage = rawMessage,
                RetryAfter = AuthorizeNetChargeOutcomeMapper.ProcessorErrorRetryAfter,
            };
        }

        /// <summary>
        /// Deletes the payment profile in the Customer Information Manager. A card that no longer exists there counts as deleted.
        /// </summary>
        public override async Task<DeleteStoredPaymentMethodRequestResult> DeleteStoredPaymentMethodAsync(DeleteStoredPaymentMethodRequest request, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);

            var card = request.StoredPaymentMethod;
            if (card == null || string.IsNullOrEmpty(card.ProviderCustomerRef) || string.IsNullOrEmpty(card.Token))
            {
                return new DeleteStoredPaymentMethodRequestResult { IsSuccess = true };
            }

            var deleteResult = await _authorizeNetClient.DeleteCustomerPaymentProfileAsync(new AuthorizeNetPaymentProfileRequest
            {
                IsLiveMode = IsLiveMode,
                ApiLogin = ApiLogin,
                TransactionKey = TransactionKey,
                CustomerProfileId = card.ProviderCustomerRef,
                CustomerPaymentProfileId = card.Token,
            });

            return new DeleteStoredPaymentMethodRequestResult
            {
                IsSuccess = deleteResult.IsSuccess,
                ErrorMessage = deleteResult.IsSuccess ? null : "The card could not be removed at the payment provider.",
            };
        }

        /// <summary>
        /// Pays a checkout order with a saved card the customer chose: a customer-initiated charge of a stored credential.
        /// </summary>
        protected virtual async Task<PostProcessPaymentRequestResult> PayWithStoredPaymentMethodAsync(PostProcessPaymentRequest request)
        {
            var payment = request.GetPayment();
            var order = request.GetOrder();

            // The caller checked that the card is the customer's and active; only an unusable reference is refused here.
            var card = request.StoredPaymentMethod;
            if (order == null || payment == null || string.IsNullOrEmpty(card.ProviderCustomerRef) || string.IsNullOrEmpty(card.Token))
            {
                return new PostProcessPaymentRequestResult { ErrorMessage = "This saved card can't be used. Choose another card." };
            }

            var transactionRequest = new AuthorizeNetCreateTransactionRequest
            {
                IsLiveMode = IsLiveMode,
                ApiLogin = ApiLogin,
                TransactionKey = TransactionKey,
                PaymentActionType = PaymentActionType,
                Amount = payment.Sum,
                CurrencyCode = payment.Currency,
                OrderId = order.Id,
                OrderNumber = order.Number,
                Profile = new AuthorizeNetProfileReference { CustomerProfileId = card.ProviderCustomerRef, CustomerPaymentProfileId = card.Token },
                ProcessingOptions = new AuthorizeNetProcessingOptions { IsStoredCredentials = true },
            };

            var transactionResult = await _authorizeNetClient.CreateTransactionAsync(transactionRequest);
            return ProcessCreateTransactionResult(transactionResult, payment, order);
        }

        /// <summary>
        /// Saves the card of an approved checkout payment in the Customer Information Manager profile of <paramref name="cardOwnerId"/>,
        /// the user who paid, and returns it, not persisted; the caller records it. A failure is logged and returns null: the payment
        /// itself stays approved.
        /// </summary>
        /// <summary>
        /// The customer's profile to add the card to, or none when the customer has no profile yet. The Accept.js nonce is
        /// spent by the first call that carries it, also by one Authorize.Net refuses, so the profile must be right first time.
        /// </summary>
        protected virtual async Task<(string CustomerProfileId, StorePaymentMethodRequestResult Failure)> FindCustomerProfileAsync(StorePaymentMethodRequest request, string merchantCustomerId)
        {
            var lookup = await LookUpCustomerProfileAsync(merchantCustomerId, customerProfileId: null);
            if (!string.IsNullOrEmpty(lookup.CustomerProfileId))
            {
                return (lookup.CustomerProfileId, null);
            }

            // Not found by the merchant customer ID: a profile made moments ago by a checkout payment is not searchable yet,
            // and a customer with two profiles of the same ID can't be found at all. A new profile would then be refused as
            // a duplicate. The profile of the customer's saved cards takes the card instead, if Authorize.Net still has it.
            if (!string.IsNullOrEmpty(request.ProviderCustomerRef))
            {
                var saved = await LookUpCustomerProfileAsync(merchantCustomerId: null, request.ProviderCustomerRef);
                if (!string.IsNullOrEmpty(saved.CustomerProfileId))
                {
                    return (saved.CustomerProfileId, null);
                }
            }

            if (lookup.IsNotFound)
            {
                return (null, null);
            }

            var errors = string.Join("; ", lookup.Errors.Select(x => $"{x.Code} {x.Description}"));
            _logger.LogWarning("Authorize.Net could not find the profile of customer {CustomerId}: {Errors}", request.CustomerId, errors);

            return (null, new StorePaymentMethodRequestResult
            {
                Outcome = ChargeOutcome.ProviderError,
                ErrorMessage = "The card could not be saved. Please try again.",
                RawCode = lookup.Errors.FirstOrDefault()?.Code,
                RawMessage = errors,
            });
        }

        private Task<AuthorizeNetCustomerLookupResult> LookUpCustomerProfileAsync(string merchantCustomerId, string customerProfileId)
        {
            return _authorizeNetClient.FindCustomerProfileIdAsync(new AuthorizeNetCustomerLookupRequest
            {
                IsLiveMode = IsLiveMode,
                ApiLogin = ApiLogin,
                TransactionKey = TransactionKey,
                MerchantCustomerId = merchantCustomerId,
                CustomerProfileId = customerProfileId,
            });
        }

        protected virtual async Task<StoredPaymentMethod> CreateCardFromTransactionAsync(AuthorizeNetTransactionResult transactionResult, CustomerOrder order, PaymentIn payment, StoredCredentialUsage usage, string cardOwnerId)
        {
            if (string.IsNullOrEmpty(cardOwnerId))
            {
                return null;
            }

            try
            {
                var profileRequest = new AuthorizeNetProfileFromTransactionRequest
                {
                    IsLiveMode = IsLiveMode,
                    ApiLogin = ApiLogin,
                    TransactionKey = TransactionKey,
                    TransactionId = transactionResult.TransactionId,
                    MerchantCustomerId = GetMerchantCustomerId(cardOwnerId),
                    // No e-mail, as in a profile made on the account page: Authorize.Net tells a duplicate profile by the merchant
                    // customer ID, description and e-mail together, so an e-mail here would make a second profile for the same user.
                    Description = GetProfileDescription(cardOwnerId),
                };

                var profileResult = await _authorizeNetClient.CreateCustomerProfileFromTransactionAsync(profileRequest);

                if (!profileResult.IsSuccess && string.IsNullOrEmpty(profileRequest.CustomerProfileId) && !string.IsNullOrEmpty(profileResult.DuplicateId))
                {
                    profileRequest.CustomerProfileId = profileResult.DuplicateId;
                    profileResult = await _authorizeNetClient.CreateCustomerProfileFromTransactionAsync(profileRequest);
                }

                var customerProfileId = profileResult.CustomerProfileId ?? profileRequest.CustomerProfileId;
                var paymentProfileId = profileResult.CustomerPaymentProfileId
                    ?? (profileResult.IsDuplicate && !string.IsNullOrEmpty(profileRequest.CustomerProfileId) ? profileResult.DuplicateId : null);

                if (string.IsNullOrEmpty(customerProfileId) || string.IsNullOrEmpty(paymentProfileId))
                {
                    _logger.LogWarning("Authorize.Net did not save the card of order {OrderId}: {Errors}",
                        order.Id, string.Join("; ", profileResult.Errors.Select(x => $"{x.Code} {x.Description}")));
                    return null;
                }

                var card = AbstractTypeFactory<StoredPaymentMethod>.TryCreateInstance();
                card.PaymentMethodCode = Code;
                card.OrganizationId = order.OrganizationId;
                card.ProviderCustomerRef = customerProfileId;
                card.Token = paymentProfileId;
                card.Brand = transactionResult.AccountType;
                card.Last4 = GetLast4(transactionResult.AccountNumber);
                card.NetworkTransactionId = transactionResult.NetworkTransactionId;
                card.InitialTransactionRef = transactionResult.TransactionId;
                card.InitialOrderId = order.Id;
                card.InitialPaymentId = payment?.Id;
                card.Usage = usage;
                await TryFillCardDetailsAsync(card, transactionResult.NetworkTransactionId);

                return card;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Saving the Authorize.Net card of order {OrderId} failed", order.Id);
                return null;
            }
        }

        /// <summary>
        /// Reads the card details of a card that is already saved at Authorize.Net: a failure here must not lose the card.
        /// </summary>
        private async Task TryFillCardDetailsAsync(StoredPaymentMethod card, string networkTransactionId)
        {
            try
            {
                await FillCardDetailsAsync(card, networkTransactionId);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Reading the details of the saved Authorize.Net card {CustomerPaymentProfileId} failed", card.Token);
            }
        }

        /// <summary>
        /// Reads the brand, last 4 digits, expiry date and original network transaction ID of a stored card.
        /// </summary>
        protected virtual async Task FillCardDetailsAsync(StoredPaymentMethod card, string networkTransactionId)
        {
            var profile = await _authorizeNetClient.GetCustomerPaymentProfileAsync(new AuthorizeNetPaymentProfileRequest
            {
                IsLiveMode = IsLiveMode,
                ApiLogin = ApiLogin,
                TransactionKey = TransactionKey,
                CustomerProfileId = card.ProviderCustomerRef,
                CustomerPaymentProfileId = card.Token,
            });

            if (!profile.IsSuccess)
            {
                return;
            }

            card.Brand ??= profile.CardType;
            card.Last4 ??= GetLast4(profile.CardNumber);
            card.NetworkTransactionId = networkTransactionId ?? profile.OriginalNetworkTransactionId ?? card.NetworkTransactionId;

            if (DateTime.TryParseExact(profile.ExpirationDate, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var expiration))
            {
                card.ExpirationYear = expiration.Year;
                card.ExpirationMonth = expiration.Month;
            }
        }

        private async Task<AuthorizeNetTransactionResult> GetTransactionDetailsAsync(string transactionId)
        {
            return await _authorizeNetClient.GetTransactionDetailsAsync(new AuthorizeNetTransactionRequest
            {
                IsLiveMode = IsLiveMode,
                ApiLogin = ApiLogin,
                TransactionKey = TransactionKey,
                TransactionId = transactionId,
            });
        }

        private async Task VoidReplacedAuthorizationAsync(PaymentIn payment, string newTransactionId)
        {
            var replacedTransactionId = payment?.OuterId;
            if (string.IsNullOrEmpty(replacedTransactionId) || replacedTransactionId == newTransactionId)
            {
                return;
            }

            try
            {
                // Release the hold of the authorization the new one replaces; an expired authorization simply can't be voided.
                var voidResult = await _authorizeNetClient.VoidTransactionAsync(new AuthorizeNetVoidTransactionRequest
                {
                    IsLiveMode = IsLiveMode,
                    ApiLogin = ApiLogin,
                    TransactionKey = TransactionKey,
                    TransactionId = replacedTransactionId,
                });

                if (voidResult?.TransactionResponse != TransactionResponse.Approved)
                {
                    _logger.LogWarning("Authorize.Net did not void the replaced authorization {TransactionId}: {Reason}", replacedTransactionId, voidResult?.TransactionMessage.Description);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Voiding the replaced Authorize.Net authorization {TransactionId} failed", replacedTransactionId);
            }
        }

        /// <summary>Card code (CVV) or address (AVS) mismatches that the merchant's filters refuse.</summary>
        private static readonly HashSet<string> _cardDetailsMismatchReasonCodes = ["27", "44", "45", "65", "127", "165"];

        private static StorePaymentMethodRequestResult GetStoreFailure(AuthorizeNetCustomerProfileResult profileResult)
        {
            var validation = new AuthorizeNetTransactionResult
            {
                TransactionResponseCode = profileResult.ValidationResponseCode ?? "3",
                TransactionErrors = string.IsNullOrEmpty(profileResult.ValidationReasonCode)
                    ? []
                    : [new AuthorizeNetTransactionMessage { Code = profileResult.ValidationReasonCode, Description = profileResult.ValidationReasonText }],
                Errors = profileResult.Errors,
            };

            var outcome = AuthorizeNetChargeOutcomeMapper.GetOutcome(validation);
            if (outcome == ChargeOutcome.Succeeded)
            {
                outcome = ChargeOutcome.ProviderError;
            }

            // The customer has just typed the card code and the billing address: a refusal by the card code or address
            // filter means they don't match the card, so the customer is asked to check them.
            if (validation.ReasonCode != null && _cardDetailsMismatchReasonCodes.Contains(validation.ReasonCode))
            {
                outcome = ChargeOutcome.SoftDecline;
            }

            // A customer profile holds at most 10 payment profiles; removing a saved card makes room for another.
            if (profileResult.Errors?.Any(x => x.Code == ModuleConstants.PaymentProfileLimitErrorCode) == true)
            {
                return new StorePaymentMethodRequestResult
                {
                    Outcome = outcome,
                    IsCardLimitReached = true,
                    ErrorMessage = "You have saved as many cards as allowed. Remove a card you no longer use, then add this one.",
                    RawCode = ModuleConstants.PaymentProfileLimitErrorCode,
                    RawMessage = profileResult.Errors.First(x => x.Code == ModuleConstants.PaymentProfileLimitErrorCode).Description,
                };
            }

            return new StorePaymentMethodRequestResult
            {
                Outcome = outcome,
                ErrorMessage = GetStoreFailureMessage(validation.ReasonCode, outcome),
                RetryAfter = validation.ReasonCode == ModuleConstants.DuplicateTransactionReasonCode ? ModuleConstants.DuplicateWindow : null,
                RawCode = validation.ReasonCode,
                RawMessage = validation.TransactionMessage.Description,
            };
        }

        /// <summary>
        /// Authorize.Net refuses the same card again within its duplicate window (2 minutes by default), also when it only
        /// verifies the card: a buyer who corrects the card code or address and saves at once is refused for that time.
        /// </summary>
        private static string GetStoreFailureMessage(string reasonCode, ChargeOutcome outcome)
        {
            if (reasonCode == ModuleConstants.DuplicateTransactionReasonCode)
            {
                return "This card was checked a moment ago. Wait two minutes, then save it again.";
            }

            return outcome is ChargeOutcome.HardDecline or ChargeOutcome.SoftDecline
                ? "The card was declined. Check the details or try another card."
                : "The card could not be saved. Please try again.";
        }

        private static string GetCustomerMessage(ChargeOutcome outcome) => outcome switch
        {
            ChargeOutcome.HardDecline => "Your card was declined. Please update your payment method.",
            ChargeOutcome.SoftDecline => "Your card was declined. We will try again later.",
            ChargeOutcome.RequiresAction => "Your bank needs you to confirm this payment.",
            _ => "The payment could not be processed. We will try again later.",
        };

        private static string GetSubsequentAuthReason(MerchantInitiatedReason reason) => reason switch
        {
            MerchantInitiatedReason.Resubmission => "resubmission",
            MerchantInitiatedReason.DelayedCharge => "delayedCharge",
            MerchantInitiatedReason.Reauthorization => "reauthorization",
            _ => null,
        };

        /// <summary>
        /// A deterministic invoice number for an idempotency key, so a repeated charge matches the original inside the duplicate window.
        /// </summary>
        public static string GetInvoiceNumber(string idempotencyKey, string orderId)
        {
            if (string.IsNullOrEmpty(idempotencyKey))
            {
                return orderId?.Length > ModuleConstants.MaxReferenceLength ? orderId[^ModuleConstants.MaxReferenceLength..] : orderId;
            }

            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(idempotencyKey));
            return Convert.ToHexString(hash)[..ModuleConstants.MaxReferenceLength];
        }

        /// <summary>
        /// Authorize.Net limits merchant customer IDs to 20 characters; platform user IDs are usually 36-character GUIDs, and the
        /// start of a GUID is unique enough. Other long IDs (e.g. imported ones) can start the same, so they are hashed.
        /// </summary>
        public static string GetMerchantCustomerId(string customerId)
        {
            if (string.IsNullOrEmpty(customerId))
            {
                return customerId;
            }

            var compact = customerId.Replace("-", string.Empty);
            if (compact.Length <= ModuleConstants.MaxReferenceLength)
            {
                return compact;
            }

            return Guid.TryParse(customerId, out _)
                ? compact[..ModuleConstants.MaxReferenceLength]
                : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(customerId)))[..ModuleConstants.MaxReferenceLength];
        }

        private static string GetProfileDescription(string customerId) => $"Virto Commerce customer {customerId}";

        private static string GetLast4(string accountNumber)
        {
            var digits = new string((accountNumber ?? string.Empty).Where(char.IsDigit).ToArray());
            return digits.Length >= 4 ? digits[^4..] : null;
        }

        private static AuthorizeNetBillingAddress GetBillingAddress(NameValueCollection parameters)
        {
            return new AuthorizeNetBillingAddress
            {
                FirstName = parameters?[ModuleConstants.BillingFirstNameParamName],
                LastName = parameters?[ModuleConstants.BillingLastNameParamName],
                Address = parameters?[ModuleConstants.BillingAddressParamName],
                City = parameters?[ModuleConstants.BillingCityParamName],
                State = parameters?[ModuleConstants.BillingStateParamName],
                Zip = parameters?[ModuleConstants.BillingZipParamName],
                Country = parameters?[ModuleConstants.BillingCountryParamName],
            };
        }


        #endregion

        /// <summary>
        /// The billing address sent to Authorize.Net with the transaction: the payment's billing address,
        /// otherwise the order's billing address. Null when the order has none.
        /// </summary>
        protected virtual AuthorizeNetBillingAddress GetBillTo(PaymentIn payment, CustomerOrder order)
        {
            var address = FindBillingAddress(payment, order);

            if (address == null)
            {
                return null;
            }

            return new AuthorizeNetBillingAddress
            {
                FirstName = address.FirstName,
                LastName = address.LastName,
                Address = string.Join(" ", new[] { address.Line1, address.Line2 }.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim())),
                City = address.City,
                State = FirstNonBlank(address.RegionName, address.RegionId),
                Zip = address.PostalCode,
                Country = FirstNonBlank(address.CountryCode, address.CountryName),
            };
        }

        private static OrdersModule.Core.Model.Address FindBillingAddress(PaymentIn payment, CustomerOrder order)
        {
            if (payment?.BillingAddress != null)
            {
                return payment.BillingAddress;
            }

            var addresses = order?.Addresses ?? [];

            return addresses.FirstOrDefault(x => x.AddressType == AddressType.Billing)
                ?? addresses.FirstOrDefault(x => x.AddressType == AddressType.BillingAndShipping);
        }

        private static string FirstNonBlank(string value, string fallback)
        {
            return !string.IsNullOrWhiteSpace(value) ? value : fallback;
        }

        private PostProcessPaymentRequestResult ProcessCreateTransactionResult(AuthorizeNetTransactionResult transactionResult, PaymentIn payment, CustomerOrder order) => transactionResult.TransactionResponse switch
        {
            TransactionResponse.Approved => ProcessApprovedResult(transactionResult, payment, order),
            TransactionResponse.Declined => ProcessDeclinedResult(transactionResult, payment),
            TransactionResponse.Error => ProcessErrorResult(transactionResult, payment),
            TransactionResponse.HeldForReview => ProcessHeldResult(transactionResult, payment),
            _ => new PostProcessPaymentRequestResult { ErrorMessage = transactionResult.TransactionMessage.Description },
        };

        private PostProcessPaymentRequestResult ProcessApprovedResult(AuthorizeNetTransactionResult transactionResult, PaymentIn payment, CustomerOrder order)
        {
            var result = new PostProcessPaymentRequestResult();

            var transactionMessage = transactionResult.TransactionMessage;

            if (PaymentActionType == ModuleConstants.Sale)
            {
                result.NewPaymentStatus = payment.PaymentStatus = PaymentStatus.Paid;
                payment.Status = payment.PaymentStatus.ToString();
                payment.IsApproved = true;
                payment.CapturedDate = DateTime.UtcNow;
                payment.Comment = $"Paid successfully. Transaction Info {transactionResult.TransactionId}{Environment.NewLine}";

                var paymentTransaction = new PaymentGatewayTransaction
                {
                    IsProcessed = true,
                    ProcessedDate = DateTime.UtcNow,
                    CurrencyCode = payment.Currency,
                    Amount = payment.Sum,
                    // Status (64) and ResponseCode (64) are short columns. The gateway can return
                    // several combined messages/warnings even on approval, so keep concise values
                    // here and put the full text in Note (2048).
                    Note = $"Transaction ID: {transactionResult.TransactionId}. {transactionMessage.Description}".Trim(),
                    Status = transactionResult.TransactionResponse.ToString(),
                    ResponseCode = transactionResult.TransactionResponseCode,
                    ResponseData = $"Account number {transactionResult.AccountNumber}",
                };

                payment.Transactions.Add(paymentTransaction);
            }

            if (PaymentActionType == ModuleConstants.AuthCapture)
            {
                result.NewPaymentStatus = payment.PaymentStatus = PaymentStatus.Authorized;
                payment.Status = payment.PaymentStatus.ToString();
            }

            result.IsSuccess = true;
            result.OrderId = order.Id;
            result.OuterId = payment.OuterId = transactionResult.TransactionId;

            order.Status = "Processing";
            payment.AuthorizedDate = DateTime.UtcNow;

            return result;
        }

        private static PostProcessPaymentRequestResult ProcessDeclinedResult(AuthorizeNetTransactionResult transactionResult, PaymentIn payment)
        {
            var transactionMessage = transactionResult.TransactionMessage.Description;

            payment.Status = PaymentStatus.Declined.ToString();
            payment.ProcessPaymentResult = new ProcessPaymentRequestResult
            {
                ErrorMessage = $"Your transaction was declined: {transactionMessage}",
            };
            payment.Comment = $"{payment.ProcessPaymentResult.ErrorMessage}{Environment.NewLine}";

            return new PostProcessPaymentRequestResult { ErrorMessage = payment.ProcessPaymentResult.ErrorMessage };
        }

        private static PostProcessPaymentRequestResult ProcessErrorResult(AuthorizeNetTransactionResult transactionResult, PaymentIn payment)
        {
            var transactionMessage = transactionResult.TransactionMessage.Description;

            payment.Status = PaymentStatus.Error.ToString();
            payment.ProcessPaymentResult = new ProcessPaymentRequestResult
            {
                ErrorMessage = $"There was an error processing your transaction: {transactionMessage}",
            };
            payment.Comment = $"{payment.ProcessPaymentResult.ErrorMessage}{Environment.NewLine}";

            return new PostProcessPaymentRequestResult { ErrorMessage = payment.ProcessPaymentResult.ErrorMessage };
        }

        private static PostProcessPaymentRequestResult ProcessHeldResult(AuthorizeNetTransactionResult transactionResult, PaymentIn payment)
        {
            var transactionMessage = transactionResult.TransactionMessage.Description;

            payment.ProcessPaymentResult = new ProcessPaymentRequestResult
            {
                ErrorMessage = $"Your transaction was held for review: {transactionMessage}",
            };
            payment.Comment = $"{payment.ProcessPaymentResult.ErrorMessage}{Environment.NewLine}";

            return new PostProcessPaymentRequestResult { ErrorMessage = payment.ProcessPaymentResult.ErrorMessage };
        }
    }
}
