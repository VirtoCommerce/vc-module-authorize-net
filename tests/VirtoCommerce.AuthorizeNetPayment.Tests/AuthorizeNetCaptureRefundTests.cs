using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using System.Xml.Serialization;
using AuthorizeNet.Api.Contracts.V1;
using FluentAssertions;
using Moq;
using VirtoCommerce.AuthorizeNetPayment.Core.Models;
using VirtoCommerce.AuthorizeNetPayment.Data.Services;
using VirtoCommerce.OrdersModule.Core.Model;
using VirtoCommerce.PaymentModule.Core.Model;
using VirtoCommerce.PaymentModule.Model.Requests;
using Xunit;
using Capture = VirtoCommerce.OrdersModule.Core.Model.Capture;
using static VirtoCommerce.AuthorizeNetPayment.Tests.AuthorizeNetPaymentMethodTestContext;

namespace VirtoCommerce.AuthorizeNetPayment.Tests;

[Trait("Category", "Unit")]
public class AuthorizeNetCaptureRefundTests
{
    [Fact]
    public void CaptureRequest_SendsTheAmount()
    {
        var request = AuthorizeNetClient.CreateCaptureRequest(new AuthorizeNetCaptureTransactionRequest { TransactionId = "1", TransactionAmount = 18.5m });

        Serialize(request).Should().Contain(">18.5</amount>");
    }

    [Fact]
    public void RefundRequest_SendsTheAmount()
    {
        var request = AuthorizeNetClient.CreateRefundRequest(new AuthorizeNetRefundTransactionRequest { TransactionId = "1", TransactionAmount = 10m, PaymentData = "1111" });

        Serialize(request).Should().Contain(">10</amount>");
    }

    [Fact]
    public async Task Refund_Approved_IsProcessed()
    {
        var context = CreateContext("settledSuccessfully");

        var result = await RefundAsync(context, PaidPayment(), 10m);

        result.IsSuccess.Should().BeTrue();
        result.NewRefundStatus.Should().Be(RefundStatus.Processed);
    }

    [Fact]
    public async Task Refund_FullAmountBeforeSettlement_VoidsAndIsProcessed()
    {
        var context = CreateContext("capturedPendingSettlement");

        var result = await RefundAsync(context, PaidPayment(), 25m);

        result.IsSuccess.Should().BeTrue();
        result.NewRefundStatus.Should().Be(RefundStatus.Processed);
        context.Client.Verify(x => x.VoidTransactionAsync(It.IsAny<AuthorizeNetVoidTransactionRequest>()), Times.Once);
    }

    [Fact]
    public async Task Refund_Declined_IsNotProcessed()
    {
        var context = CreateContext("settledSuccessfully");
        context.Client.Setup(x => x.RefundTransactionAsync(It.IsAny<AuthorizeNetRefundTransactionRequest>()))
            .ReturnsAsync(new AuthorizeNetTransactionResult { TransactionResponseCode = "3" });

        var result = await RefundAsync(context, PaidPayment(), 10m);

        result.IsSuccess.Should().BeFalse();
        result.NewRefundStatus.Should().NotBe(RefundStatus.Processed);
    }

    [Theory]
    [InlineData(5, PaymentStatus.PartiallyRefunded)]
    [InlineData(15, PaymentStatus.Refunded)]
    [InlineData(0, PaymentStatus.Refunded)] // no amount: everything that is left
    public async Task Refund_AfterPartialRefund_ReturnsTheRest(int amount, PaymentStatus expectedStatus)
    {
        var context = CreateContext("settledSuccessfully");
        var payment = PaidPayment();
        payment.PaymentStatus = PaymentStatus.PartiallyRefunded;
        payment.Refunds =
        [
            new Refund { Amount = 10m, Status = nameof(RefundStatus.Processed) },
            new Refund { Amount = 7m, Status = nameof(RefundStatus.Rejected) },
            new Refund { Amount = amount, Status = nameof(RefundStatus.Pending) }, // the one being processed
        ];

        var result = await RefundAsync(context, payment, amount);

        result.IsSuccess.Should().BeTrue();
        result.NewPaymentStatus.Should().Be(expectedStatus);
        VerifyRefunded(context, amount == 0 ? 15m : amount);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(18.5)]
    public async Task Refund_AfterPartialCapture_ReturnsTheCapturedAmount(double amount)
    {
        var context = CreateContext("settledSuccessfully");

        var result = await RefundAsync(context, PartiallyCapturedPayment(), (decimal)amount);

        result.IsSuccess.Should().BeTrue();
        result.NewPaymentStatus.Should().Be(PaymentStatus.Refunded);
        VerifyRefunded(context, 18.5m);
    }

    [Fact]
    public async Task Refund_MoreThanIsLeft_IsRefusedWithoutCallingTheGateway()
    {
        var context = CreateContext("settledSuccessfully");

        var result = await RefundAsync(context, PartiallyCapturedPayment(), 25m);

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("18.50");
        context.Client.Verify(x => x.RefundTransactionAsync(It.IsAny<AuthorizeNetRefundTransactionRequest>()), Times.Never);
        context.Client.Verify(x => x.VoidTransactionAsync(It.IsAny<AuthorizeNetVoidTransactionRequest>()), Times.Never);
    }

    [Fact]
    public async Task Refund_SettledTransaction_KeepsTheRefundTransactionId()
    {
        var context = CreateContext("settledSuccessfully");

        var result = await RefundAsync(context, PaidPayment(), 10m);

        result.OuterId.Should().Be("refund-1");
    }

    [Fact]
    public async Task Refund_Void_KeepsTheVoidedTransactionId()
    {
        var context = CreateContext("capturedPendingSettlement");

        var result = await RefundAsync(context, PaidPayment(), 25m);

        result.OuterId.Should().Be("txn-1");
    }

    [Fact]
    public async Task Refund_Declined_HasNoTransactionId()
    {
        var context = CreateContext("capturedPendingSettlement");
        context.Client.Setup(x => x.VoidTransactionAsync(It.IsAny<AuthorizeNetVoidTransactionRequest>()))
            .ReturnsAsync(new AuthorizeNetTransactionResult { TransactionResponseCode = "3" });

        var result = await RefundAsync(context, PaidPayment(), 25m);

        result.IsSuccess.Should().BeFalse();
        result.OuterId.Should().BeNull();
    }

    [Fact]
    public async Task Capture_KeepsTheCaptureTransactionId()
    {
        var context = new AuthorizeNetPaymentMethodTestContext();
        context.Client.Setup(x => x.CaptureTransactionAsync(It.IsAny<AuthorizeNetCaptureTransactionRequest>())).ReturnsAsync(Approved("capture-1"));
        var payment = new PaymentIn { Id = "payment-1", OuterId = "txn-1", Sum = 25m, PaymentStatus = PaymentStatus.Authorized };

        var result = await context.Method.CaptureProcessPaymentAsync(
            new CapturePaymentRequest { Payment = payment, Order = new CustomerOrder { Id = "order-1" }, CaptureAmount = 18.5m },
            TestContext.Current.CancellationToken);

        result.IsSuccess.Should().BeTrue();
        result.OuterId.Should().Be("capture-1");
    }

    [Theory]
    [InlineData(10, false)]
    [InlineData(25, true)]
    public async Task Refund_SetsVoidedDateOnlyWhenNothingIsLeft(int amount, bool expected)
    {
        var context = CreateContext("settledSuccessfully");
        var payment = PaidPayment();

        await RefundAsync(context, payment, amount);

        payment.VoidedDate.HasValue.Should().Be(expected);
    }

    private static AuthorizeNetPaymentMethodTestContext CreateContext(string transactionStatus)
    {
        var context = new AuthorizeNetPaymentMethodTestContext();
        context.Client.Setup(x => x.GetTransactionDetailsAsync(It.IsAny<AuthorizeNetTransactionRequest>()))
            .ReturnsAsync(new AuthorizeNetTransactionResult { TransactionStatus = transactionStatus, PaymentData = "1111" });
        context.Client.Setup(x => x.RefundTransactionAsync(It.IsAny<AuthorizeNetRefundTransactionRequest>())).ReturnsAsync(Approved("refund-1"));
        context.Client.Setup(x => x.VoidTransactionAsync(It.IsAny<AuthorizeNetVoidTransactionRequest>())).ReturnsAsync(Approved("void-1"));
        return context;
    }

    private static PaymentIn PaidPayment()
    {
        return new PaymentIn { Id = "payment-1", OuterId = "txn-1", Sum = 25m, PaymentStatus = PaymentStatus.Paid, IsApproved = true };
    }

    private static PaymentIn PartiallyCapturedPayment()
    {
        var payment = PaidPayment();
        payment.Captures =
        [
            new Capture { Amount = 18.5m, Status = nameof(CaptureStatus.Processed) },
            new Capture { Amount = 25m, Status = nameof(CaptureStatus.Rejected) },
        ];
        return payment;
    }

    private static Task<RefundPaymentRequestResult> RefundAsync(AuthorizeNetPaymentMethodTestContext context, PaymentIn payment, decimal amount)
    {
        var request = new RefundPaymentRequest { Payment = payment, Order = new CustomerOrder { Id = "order-1" }, AmountToRefund = amount };
        return context.Method.RefundProcessPaymentAsync(request, TestContext.Current.CancellationToken);
    }

    private static void VerifyRefunded(AuthorizeNetPaymentMethodTestContext context, decimal amount)
    {
        context.Client.Verify(x => x.RefundTransactionAsync(It.Is<AuthorizeNetRefundTransactionRequest>(r => r.TransactionAmount == amount)), Times.Once);
    }

    private static string Serialize(transactionRequestType request)
    {
        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        new XmlSerializer(typeof(transactionRequestType)).Serialize(writer, request);
        return writer.ToString();
    }
}
