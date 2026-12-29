using System.Collections.Generic;
using System.Collections.Specialized;
using System.Threading.Tasks;
using Microsoft.Extensions.Options;
using VirtoCommerce.AuthorizeNetPayment.Core;
using VirtoCommerce.AuthorizeNetPayment.Core.Models;
using VirtoCommerce.AuthorizeNetPayment.Core.Services;
using VirtoCommerce.AuthorizeNetPayment.Data.Extensions;
using VirtoCommerce.AuthorizeNetPayment.Data.Providers;
using VirtoCommerce.CoreModule.Core.Common;
using VirtoCommerce.OrdersModule.Core.Model;
using VirtoCommerce.PaymentModule.Core.Model;
using VirtoCommerce.PaymentModule.Model.Requests;
using Xunit;
using OrderAddress = VirtoCommerce.OrdersModule.Core.Model.Address;

namespace VirtoCommerce.AuthorizeNetPayment.Tests
{
    public class AuthorizeNetBillToTests
    {
        [Fact]
        public async Task PostProcessPayment_SendsThePaymentBillingAddress()
        {
            var client = new RecordingClient();
            var payment = NewPayment();
            payment.BillingAddress = new OrderAddress
            {
                AddressType = AddressType.Billing,
                FirstName = "Claire",
                LastName = "Whitmore",
                Line1 = "1 Riverside Way",
                Line2 = "Floor 3",
                City = "London",
                RegionName = "Greater London",
                PostalCode = "SE1 9PG",
                CountryCode = "GBR",
                CountryName = "United Kingdom",
            };

            await PostProcess(client, payment, NewOrder(payment));

            var billTo = client.Sent.BillTo;
            Assert.NotNull(billTo);
            Assert.Equal("Claire", billTo.FirstName);
            Assert.Equal("Whitmore", billTo.LastName);
            Assert.Equal("1 Riverside Way Floor 3", billTo.Address);
            Assert.Equal("London", billTo.City);
            Assert.Equal("Greater London", billTo.State);
            Assert.Equal("SE1 9PG", billTo.Zip);
            Assert.Equal("GBR", billTo.Country);
        }

        [Fact]
        public async Task PostProcessPayment_WithoutPaymentBillingAddress_SendsTheOrderBillingAddress()
        {
            var client = new RecordingClient();
            var payment = NewPayment();
            var order = NewOrder(payment);
            order.Addresses = new List<OrderAddress>
            {
                new() { AddressType = AddressType.Shipping, Line1 = "Unit 2, Bermondsey Trading Estate", PostalCode = "SE16 3LL" },
                new() { AddressType = AddressType.Billing, Line1 = "1 Riverside Way", City = "London", RegionId = "LND", PostalCode = "SE1 9PG", CountryName = "United Kingdom" },
            };

            await PostProcess(client, payment, order);

            var billTo = client.Sent.BillTo;
            Assert.NotNull(billTo);
            Assert.Equal("1 Riverside Way", billTo.Address);
            Assert.Equal("LND", billTo.State);
            Assert.Equal("SE1 9PG", billTo.Zip);
            Assert.Equal("United Kingdom", billTo.Country);
        }

        [Fact]
        public async Task PostProcessPayment_WithoutBillingAddress_SendsNoBillTo()
        {
            var client = new RecordingClient();
            var payment = NewPayment();
            var order = NewOrder(payment);
            order.Addresses = new List<OrderAddress>
            {
                new() { AddressType = AddressType.Shipping, Line1 = "Unit 2, Bermondsey Trading Estate", PostalCode = "SE16 3LL" },
            };

            await PostProcess(client, payment, order);

            Assert.Null(client.Sent.BillTo);
        }

        [Fact]
        public void CutToGatewayLimits_CutsFieldsToTheGatewayLimits()
        {
            var address = new AuthorizeNetBillingAddress
            {
                FirstName = new string('f', 80),
                LastName = "  Whitmore  ",
                Address = new string('a', 100),
                City = new string('c', 50),
                State = new string('s', 50),
                Zip = new string('z', 30),
                Country = new string('n', 70),
            };

            var result = address.CutToGatewayLimits();

            Assert.Equal(AuthorizeApiExtensions.MaxNameLength, result.FirstName.Length);
            Assert.Equal("Whitmore", result.LastName);
            Assert.Equal(AuthorizeApiExtensions.MaxAddressLength, result.Address.Length);
            Assert.Equal(AuthorizeApiExtensions.MaxCityLength, result.City.Length);
            Assert.Equal(AuthorizeApiExtensions.MaxStateLength, result.State.Length);
            Assert.Equal(AuthorizeApiExtensions.MaxZipLength, result.Zip.Length);
            Assert.Equal(AuthorizeApiExtensions.MaxCountryLength, result.Country.Length);
        }

        [Fact]
        public void CutToGatewayLimits_EmptyAddress_IsNotSent()
        {
            Assert.Null(((AuthorizeNetBillingAddress)null).CutToGatewayLimits());
            Assert.Null(new AuthorizeNetBillingAddress { Address = " ", Zip = "" }.CutToGatewayLimits());
        }

        private static PaymentIn NewPayment()
        {
            return new PaymentIn { Id = "payment-1", Sum = 458.08m, Currency = "GBP", Transactions = new List<PaymentGatewayTransaction>() };
        }

        private static CustomerOrder NewOrder(PaymentIn payment)
        {
            return new CustomerOrder
            {
                Id = "4d725eef-f4a4-472c-8307-fc2c85914d99",
                Number = "CO261208-00001",
                InPayments = new List<PaymentIn> { payment },
            };
        }

        private static Task<PostProcessPaymentRequestResult> PostProcess(IAuthorizeNetClient client, PaymentIn payment, CustomerOrder order)
        {
            var method = new AuthorizeNetPaymentMethod(client, null, Options.Create(new AuthorizeNetPaymentMethodOptions()), Microsoft.Extensions.Logging.Abstractions.NullLogger<AuthorizeNetPaymentMethod>.Instance);

            return method.PostProcessPaymentAsync(new PostProcessPaymentRequest
            {
                Payment = payment,
                Order = order,
                Parameters = new NameValueCollection
                {
                    { ModuleConstants.DataDescriptorParamName, "COMMON.ACCEPT.INAPP.PAYMENT" },
                    { ModuleConstants.DataValueParamName, "nonce" },
                },
            });
        }

        private sealed class RecordingClient : IAuthorizeNetClient
        {
            public AuthorizeNetCreateTransactionRequest Sent { get; private set; }

            public AuthorizeNetTransactionResult CreateTransaction(AuthorizeNetCreateTransactionRequest request)
            {
                Sent = request;
                return new AuthorizeNetTransactionResult { TransactionResponseCode = "1", TransactionId = "80064108785" };
            }

            public Task<AuthorizeNetTransactionResult> CreateTransactionAsync(AuthorizeNetCreateTransactionRequest request)
            {
                return Task.FromResult(CreateTransaction(request));
            }

            public AuthorizeNetTokenResult GetPublicClientKey(AuthorizeNetTokenRequest request) => throw new System.NotSupportedException();
            public Task<AuthorizeNetTokenResult> GetPublicClientKeyAsync(AuthorizeNetTokenRequest request) => throw new System.NotSupportedException();
            public AuthorizeNetTransactionResult GetTransactionDetails(AuthorizeNetTransactionRequest request) => throw new System.NotSupportedException();
            public Task<AuthorizeNetTransactionResult> GetTransactionDetailsAsync(AuthorizeNetTransactionRequest request) => throw new System.NotSupportedException();
            public AuthorizeNetTransactionResult CaptureTransaction(AuthorizeNetCaptureTransactionRequest request) => throw new System.NotSupportedException();
            public Task<AuthorizeNetTransactionResult> CaptureTransactionAsync(AuthorizeNetCaptureTransactionRequest request) => throw new System.NotSupportedException();
            public AuthorizeNetTransactionResult RefundTransaction(AuthorizeNetRefundTransactionRequest request) => throw new System.NotSupportedException();
            public Task<AuthorizeNetTransactionResult> RefundTransactionAsync(AuthorizeNetRefundTransactionRequest request) => throw new System.NotSupportedException();
            public AuthorizeNetTransactionResult VoidTransaction(AuthorizeNetVoidTransactionRequest request) => throw new System.NotSupportedException();
            public Task<AuthorizeNetTransactionResult> VoidTransactionAsync(AuthorizeNetVoidTransactionRequest request) => throw new System.NotSupportedException();
            public Task<AuthorizeNetCustomerLookupResult> FindCustomerProfileIdAsync(AuthorizeNetCustomerLookupRequest request) => throw new System.NotSupportedException();
            public Task<AuthorizeNetCustomerProfileResult> CreateCustomerProfileAsync(AuthorizeNetCustomerProfileRequest request) => throw new System.NotSupportedException();
            public Task<AuthorizeNetCustomerProfileResult> CreateCustomerProfileFromTransactionAsync(AuthorizeNetProfileFromTransactionRequest request) => throw new System.NotSupportedException();
            public Task<AuthorizeNetPaymentProfileResult> GetCustomerPaymentProfileAsync(AuthorizeNetPaymentProfileRequest request) => throw new System.NotSupportedException();
            public Task<AuthorizeNetBaseResult> DeleteCustomerPaymentProfileAsync(AuthorizeNetPaymentProfileRequest request) => throw new System.NotSupportedException();
        }
    }
}
