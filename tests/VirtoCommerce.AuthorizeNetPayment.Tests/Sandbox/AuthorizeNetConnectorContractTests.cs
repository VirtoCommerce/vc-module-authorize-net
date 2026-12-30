using System.Collections.Specialized;
using VirtoCommerce.AuthorizeNetPayment.Core;
using VirtoCommerce.PaymentModule.Model.Requests;
using VirtoCommerce.ProductSubscription.ConnectorTestKit;

namespace VirtoCommerce.AuthorizeNetPayment.Tests.Sandbox;

/// <summary>
/// The stored credential contract tests against the Authorize.Net sandbox.
/// Skipped unless <c>AUTHORIZENET_API_LOGIN_ID</c> and <c>AUTHORIZENET_TRANSACTION_KEY</c> are set.
/// </summary>
public class AuthorizeNetConnectorContractTests : StoredCredentialConnectorContractTests
{
    public AuthorizeNetConnectorContractTests()
        : base(() => AuthorizeNetSandbox.CreateConnector(), new AuthorizeNetSandboxScenarios())
    {
    }

    /// <summary>
    /// An Accept payment nonce is single-use, so every store request gets a new one for the scenario's test card.
    /// </summary>
    protected override StorePaymentMethodRequest CreateStoreRequest(CardScenario card)
    {
        var request = base.CreateStoreRequest(card);
        var testCard = card.StoreParameters;

        request.Parameters = string.IsNullOrEmpty(testCard?[AuthorizeNetSandboxScenarios.CardNumberKey]) || !AuthorizeNetSandbox.IsConfigured
            ? new NameValueCollection()
            : AuthorizeNetSandbox.GetCardParametersAsync(
                testCard[AuthorizeNetSandboxScenarios.CardNumberKey],
                testCard[AuthorizeNetSandboxScenarios.ExpirationKey],
                testCard[AuthorizeNetSandboxScenarios.CardCodeKey],
                CancellationToken).GetAwaiter().GetResult();

        // The billing address the storefront collects with the card; the $0 validation needs it for AVS.
        request.Parameters[ModuleConstants.BillingFirstNameParamName] = "Contract";
        request.Parameters[ModuleConstants.BillingLastNameParamName] = "Test";
        request.Parameters[ModuleConstants.BillingAddressParamName] = "1 Main St";
        request.Parameters[ModuleConstants.BillingZipParamName] = "98004";

        return request;
    }
}
