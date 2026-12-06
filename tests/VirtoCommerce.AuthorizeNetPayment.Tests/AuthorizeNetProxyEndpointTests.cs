using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using VirtoCommerce.AuthorizeNetPayment.Core.Models;
using VirtoCommerce.AuthorizeNetPayment.Core.Services;
using VirtoCommerce.AuthorizeNetPayment.Data.Providers;
using VirtoCommerce.AuthorizeNetPayment.Data.Services;
using VirtoCommerce.OrdersModule.Core.Model;
using VirtoCommerce.PaymentModule.Model.Requests;
using Xunit;

namespace VirtoCommerce.AuthorizeNetPayment.Tests
{
    [Trait("Category", "Unit")]
    public class AuthorizeNetProxyEndpointTests
    {
        private const string AllowedEndpoint = "https://gateway.example.com/v1/gateway/outboundRoutes/";
        private const string AllowedClientName = "Skyflow";
        private const string DeclinedResponseCode = "2";
        private const string EndpointUrl = "https://gateway.example.com/v1/gateway/outboundRoutes/route-id/xml/v1/request.api";

        [Fact]
        public async Task PostProcessPayment_ProxyNotConfigured_DoesNotCallTheGateway()
        {
            var client = FakeAuthorizeNetClient.Create();
            var method = CreatePaymentMethod(client, new AuthorizeNetPaymentMethodOptions());

            var result = await method.PostProcessPaymentAsync(CreateCardRequest(EndpointUrl, AllowedClientName), TestContext.Current.CancellationToken);

            Assert.False(result.IsSuccess);
            Assert.False(string.IsNullOrEmpty(result.ErrorMessage));
            Assert.Null(client.CreateTransactionRequest);
        }

        [Fact]
        public async Task PostProcessPayment_ConfiguredEndpointAndClient_SendsTheTransaction()
        {
            var client = FakeAuthorizeNetClient.Create();
            var method = CreatePaymentMethod(client, CreateAllowListOptions());

            await method.PostProcessPaymentAsync(CreateCardRequest(EndpointUrl, AllowedClientName), TestContext.Current.CancellationToken);

            Assert.NotNull(client.CreateTransactionRequest);
            Assert.Equal(EndpointUrl, client.CreateTransactionRequest.CreditCard.ProxyEndpointUrl);
            Assert.Equal(AllowedClientName, client.CreateTransactionRequest.CreditCard.ProxyHttpClientName);
        }

        [Theory]
        [InlineData("https://other.example.com/v1/gateway/outboundRoutes/route-id")]
        [InlineData("https://gateway.example.com.other.example/v1/gateway/outboundRoutes/route-id")]
        [InlineData("http://gateway.example.com/v1/gateway/outboundRoutes/route-id")]
        [InlineData("https://gateway.example.com:8443/v1/gateway/outboundRoutes/route-id")]
        [InlineData("https://gateway.example.com/v1/other")]
        [InlineData("https://gateway.example.com/v1/gateway/outboundRoutesX/route-id")]
        [InlineData("https://user@gateway.example.com/v1/gateway/outboundRoutes/route-id")]
        [InlineData("/v1/gateway/outboundRoutes/route-id")]
        [InlineData("https://gateway.example.com/v1/gateway/outboundRoutes/route-id?x=1")]
        [InlineData("https://gateway.example.com/v1/gateway/outboundRoutes/route-id#x")]
        [InlineData("https://gateway.example.com/v1/gateway/outboundRoutes/..%2F..%2Fother")]
        [InlineData("https://gateway.example.com/v1/gateway/outboundRoutes/../../other")]
        [InlineData("not a url")]
        [InlineData(null)]
        public async Task PostProcessPayment_EndpointNotConfigured_DoesNotCallTheGateway(string endpointUrl)
        {
            var client = FakeAuthorizeNetClient.Create();
            var method = CreatePaymentMethod(client, CreateAllowListOptions());

            var result = await method.PostProcessPaymentAsync(CreateCardRequest(endpointUrl, AllowedClientName), TestContext.Current.CancellationToken);

            Assert.False(result.IsSuccess);
            Assert.Null(client.CreateTransactionRequest);
        }

        [Theory]
        [InlineData("OtherClient")]
        [InlineData("skyflow")]
        [InlineData("")]
        [InlineData(null)]
        public async Task PostProcessPayment_HttpClientNameNotConfigured_DoesNotCallTheGateway(string clientName)
        {
            var client = FakeAuthorizeNetClient.Create();
            var method = CreatePaymentMethod(client, CreateAllowListOptions());

            var result = await method.PostProcessPaymentAsync(CreateCardRequest(EndpointUrl, clientName), TestContext.Current.CancellationToken);

            Assert.False(result.IsSuccess);
            Assert.Null(client.CreateTransactionRequest);
        }

        [Fact]
        public async Task PostProcessPayment_ExactEndpointConfigured_AllowsOnlyThatEndpoint()
        {
            var options = new AuthorizeNetPaymentMethodOptions
            {
                AllowedProxyEndpoints = [EndpointUrl],
                AllowedProxyHttpClientNames = [AllowedClientName],
            };

            var allowedClient = FakeAuthorizeNetClient.Create();
            await CreatePaymentMethod(allowedClient, options).PostProcessPaymentAsync(CreateCardRequest(EndpointUrl, AllowedClientName), TestContext.Current.CancellationToken);
            Assert.NotNull(allowedClient.CreateTransactionRequest);

            var deniedClient = FakeAuthorizeNetClient.Create();
            await CreatePaymentMethod(deniedClient, options).PostProcessPaymentAsync(CreateCardRequest(EndpointUrl + "/more", AllowedClientName), TestContext.Current.CancellationToken);
            Assert.Null(deniedClient.CreateTransactionRequest);
        }

        [Theory]
        [InlineData("https://GATEWAY.example.com/v1/gateway/outboundRoutes/route-id")]
        [InlineData("https://gateway.example.com:443/v1/gateway/outboundRoutes/route-id")]
        public async Task PostProcessPayment_EquivalentHost_SendsTheTransaction(string endpointUrl)
        {
            var client = FakeAuthorizeNetClient.Create();
            var method = CreatePaymentMethod(client, CreateAllowListOptions());

            await method.PostProcessPaymentAsync(CreateCardRequest(endpointUrl, AllowedClientName), TestContext.Current.CancellationToken);

            Assert.NotNull(client.CreateTransactionRequest);
        }

        [Fact]
        public async Task PostProcessPayment_EntryWithoutPath_AllowsOnlyTheRoot()
        {
            var options = new AuthorizeNetPaymentMethodOptions
            {
                AllowedProxyEndpoints = ["https://gateway.example.com"],
                AllowedProxyHttpClientNames = [AllowedClientName],
            };
            var client = FakeAuthorizeNetClient.Create();

            await CreatePaymentMethod(client, options).PostProcessPaymentAsync(CreateCardRequest(EndpointUrl, AllowedClientName), TestContext.Current.CancellationToken);

            Assert.Null(client.CreateTransactionRequest);
        }

        [Fact]
        public async Task PostProcessPayment_AllowListsNull_DoesNotCallTheGateway()
        {
            var options = new AuthorizeNetPaymentMethodOptions { AllowedProxyEndpoints = null, AllowedProxyHttpClientNames = null };
            var client = FakeAuthorizeNetClient.Create();

            var result = await CreatePaymentMethod(client, options).PostProcessPaymentAsync(CreateCardRequest(EndpointUrl, AllowedClientName), TestContext.Current.CancellationToken);

            Assert.False(result.IsSuccess);
            Assert.Null(client.CreateTransactionRequest);
        }

        [Fact]
        public async Task PostProcessPayment_AcceptJsNonce_IsNotAffected()
        {
            var client = FakeAuthorizeNetClient.Create();
            var method = CreatePaymentMethod(client, new AuthorizeNetPaymentMethodOptions());
            var request = CreateRequest();
            request.Parameters["dataDescriptor"] = "COMMON.ACCEPT.INAPP.PAYMENT";
            request.Parameters["dataValue"] = "nonce";

            await method.PostProcessPaymentAsync(request, TestContext.Current.CancellationToken);

            Assert.NotNull(client.CreateTransactionRequest);
            Assert.Null(client.CreateTransactionRequest.CreditCard);
        }

        private static AuthorizeNetPaymentMethodOptions CreateAllowListOptions()
        {
            return new AuthorizeNetPaymentMethodOptions
            {
                AllowedProxyEndpoints = [AllowedEndpoint],
                AllowedProxyHttpClientNames = [AllowedClientName],
            };
        }

        private static AuthorizeNetPaymentMethod CreatePaymentMethod(FakeAuthorizeNetClient client, AuthorizeNetPaymentMethodOptions options)
        {
            var services = new ServiceCollection();
            services.AddSingleton(client.Client);
            services.AddSingleton(Options.Create(options));
            services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
            services.AddSingleton<IAuthorizeNetCheckoutService, AuthorizeNetCheckoutService>();

            using var serviceProvider = services.BuildServiceProvider();
            var method = ActivatorUtilities.CreateInstance<AuthorizeNetPaymentMethod>(serviceProvider);
            method.Settings = [];

            return method;
        }

        private static PostProcessPaymentRequest CreateCardRequest(string endpointUrl, string clientName)
        {
            var request = CreateRequest();
            request.Parameters["CreditCard"] = "{\"Cvv\":\"123\",\"CardNumber\":\"4111111111111111\",\"CardExpiration\":\"12/30\"}";
            if (endpointUrl != null)
            {
                request.Parameters["ProxyEndpointUrl"] = endpointUrl;
            }
            if (clientName != null)
            {
                request.Parameters["ProxyHttpClientName"] = clientName;
            }
            return request;
        }

        private static PostProcessPaymentRequest CreateRequest()
        {
            var payment = new PaymentIn { Id = "payment", Sum = 10m, Currency = "USD", Transactions = new List<PaymentGatewayTransaction>() };
            var order = new CustomerOrder { Id = "0123456789012345678901234567890123456789", Number = "CO1" };

            return new PostProcessPaymentRequest
            {
                Payment = payment,
                Order = order,
                Parameters = new NameValueCollection(),
            };
        }

        /// <summary>
        /// Records the transaction the payment method sends. Built with DispatchProxy, so it keeps compiling when the client interface grows.
        /// </summary>
        public class FakeAuthorizeNetClient : DispatchProxy
        {
            public AuthorizeNetCreateTransactionRequest CreateTransactionRequest { get; private set; }

            public IAuthorizeNetClient Client { get; private set; }

            public static FakeAuthorizeNetClient Create()
            {
                var client = Create<IAuthorizeNetClient, FakeAuthorizeNetClient>();
                var fake = (FakeAuthorizeNetClient)(object)client;
                fake.Client = client;
                return fake;
            }

            protected override object Invoke(MethodInfo targetMethod, object[] args)
            {
                if (targetMethod?.Name == nameof(IAuthorizeNetClient.CreateTransactionAsync))
                {
                    CreateTransactionRequest = (AuthorizeNetCreateTransactionRequest)args[0];
                    return Task.FromResult(new AuthorizeNetTransactionResult { TransactionResponseCode = DeclinedResponseCode });
                }

                throw new NotSupportedException(targetMethod?.Name);
            }
        }
    }
}
