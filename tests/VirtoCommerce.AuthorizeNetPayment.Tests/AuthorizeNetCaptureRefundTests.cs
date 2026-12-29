using System.Collections.Specialized;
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

    [Fact]
    public async Task Refund_EverythingLeft_LeavesOutARefundThatMayHaveBeenPaid()
    {
        // The order is cancelled: no amount and no refund document of its own. The pending refund may have been paid.
        var context = CreateContext("settledSuccessfully");
        var payment = PaidPayment();
        payment.Refunds = [ProcessedRefund(10m), PendingRefund(5m, null)];

        var result = await RefundAsync(context, payment, 0m);

        result.IsSuccess.Should().BeTrue();
        VerifyRefunded(context, 10m);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("refund-2")]
    public async Task Refund_CountsTheOtherPendingRefundButNotItself(string transactionId)
    {
        var payment = PaidPayment();
        payment.Refunds = [ProcessedRefund(10m), PendingRefund(5m, null), PendingRefund(10m, transactionId)];
        var context = CreateContext("settledSuccessfully");

        var result = await RefundAsync(context, payment, 10m, transactionId);

        result.IsSuccess.Should().BeTrue();
        result.NewPaymentStatus.Should().Be(PaymentStatus.Refunded);

        payment.PaymentStatus = PaymentStatus.PartiallyRefunded;
        payment.Refunds = [ProcessedRefund(10m), PendingRefund(5m, null), PendingRefund(11m, transactionId)];
        var tooMuch = await RefundAsync(context, payment, 11m, transactionId);

        tooMuch.IsSuccess.Should().BeFalse();
        tooMuch.ErrorMessage.Should().Contain("10.00");
    }

    [Fact]
    public async Task Refund_BeforeSettlement_PendingRefundDoesNotStopTheVoid()
    {
        // Nothing can be refunded before settlement, so the pending refund can't have been paid.
        var context = CreateContext("capturedPendingSettlement");
        var payment = PaidPayment();
        payment.Refunds = [PendingRefund(5m, "refund-1")];

        var result = await RefundAsync(context, payment, 0m);

        result.IsSuccess.Should().BeTrue();
        context.Client.Verify(x => x.VoidTransactionAsync(It.IsAny<AuthorizeNetVoidTransactionRequest>()), Times.Once);
    }

    [Theory]
    [InlineData(18.5, 18.5)]
    [InlineData(null, 25)]
    public async Task Refund_CaptureDocumentsButNoneProcessed_UsesTheSettledAmount(double? settledAmount, double expected)
    {
        var context = CreateContext("settledSuccessfully", (decimal?)settledAmount);
        var payment = PaidPayment();
        payment.Captures = [new Capture { Amount = 18.5m, Status = nameof(CaptureStatus.Rejected) }];

        var result = await RefundAsync(context, payment, 0m);

        result.IsSuccess.Should().BeTrue();
        VerifyRefunded(context, (decimal)expected);
    }

    [Theory]
    [InlineData(18.51)]
    [InlineData(18.505)]
    public async Task Refund_AmountsAreComparedInCents(double amount)
    {
        var context = CreateContext("settledSuccessfully");
        var payment = PaidPayment();
        payment.Sum = 18.505m;

        var result = await RefundAsync(context, payment, (decimal)amount);

        result.IsSuccess.Should().BeTrue();
        result.NewPaymentStatus.Should().Be(PaymentStatus.Refunded);
        VerifyRefunded(context, 18.51m);
    }

    private static Refund ProcessedRefund(decimal amount) => new() { Amount = amount, Status = nameof(RefundStatus.Processed) };

    private static Refund PendingRefund(decimal amount, string transactionId) => new() { Amount = amount, TransactionId = transactionId, Status = nameof(RefundStatus.Pending) };

    private static AuthorizeNetPaymentMethodTestContext CreateContext(string transactionStatus, decimal? settledAmount = null)
    {
        var context = new AuthorizeNetPaymentMethodTestContext();
        context.Client.Setup(x => x.GetTransactionDetailsAsync(It.IsAny<AuthorizeNetTransactionRequest>()))
            .ReturnsAsync(new AuthorizeNetTransactionResult { TransactionStatus = transactionStatus, PaymentData = "1111", SettleAmount = settledAmount });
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

    private static Task<RefundPaymentRequestResult> RefundAsync(AuthorizeNetPaymentMethodTestContext context, PaymentIn payment, decimal amount, string transactionId = null)
    {
        var request = new RefundPaymentRequest
        {
            Payment = payment,
            Order = new CustomerOrder { Id = "order-1" },
            AmountToRefund = amount,
            Parameters = new NameValueCollection { { "TransactionId", transactionId ?? string.Empty } }, // as the Orders module sends it
        };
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
