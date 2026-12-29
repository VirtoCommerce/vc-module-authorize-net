using System;
using System.Collections.Generic;
using VirtoCommerce.Platform.Core.Settings;

namespace VirtoCommerce.AuthorizeNetPayment.Core
{
    public static class ModuleConstants
    {
        public const string Test = "test";
        public const string Real = "real";

        public const string Sale = "Sale";
        public const string AuthCapture = "Authorization/Capture";

        public const string DataDescriptorParamName = "dataDescriptor";
        public const string DataValueParamName = "dataValue";

        /// <summary>The card's billing address, posted with a card saved from the customer's account.</summary>
        public const string BillingFirstNameParamName = "billingFirstName";
        public const string BillingLastNameParamName = "billingLastName";
        public const string BillingAddressParamName = "billingAddress";
        public const string BillingCityParamName = "billingCity";
        public const string BillingStateParamName = "billingState";
        public const string BillingZipParamName = "billingZip";
        public const string BillingCountryParamName = "billingCountry";

        /// <summary>
        /// How long the gateway answers a repeated stored-card charge with the original transaction: the maximum, eight hours.
        /// </summary>
        public const int StoredPaymentDuplicateWindowSeconds = 28800;

        /// <summary>The response reason code of a transaction refused as a duplicate of one sent within the duplicate window.</summary>
        public const string DuplicateTransactionReasonCode = "11";

        /// <summary>The customer profile already holds the most payment profiles Authorize.Net allows (10).</summary>
        public const string PaymentProfileLimitErrorCode = "E00042";

        /// <summary>Authorize.Net's default duplicate window: the same card and amount are refused again for this long.</summary>
        public static readonly TimeSpan DuplicateWindow = TimeSpan.FromMinutes(2);

        /// <summary>Decimal places of an amount paid in cents.</summary>
        public const int AmountDecimals = 2;

        /// <summary>Authorize.Net limits merchant customer IDs and invoice numbers to 20 characters.</summary>
        public const int MaxReferenceLength = 20;

        public static class Settings
        {
            public static class General
            {
                public static readonly SettingDescriptor Mode = new SettingDescriptor
                {
                    Name = "VirtoCommerce.Payment.AuthorizeNetPayment.Mode",
                    GroupName = "Payment|Authorize.Net Accept",
                    ValueType = SettingValueType.ShortText,
                    AllowedValues = new[] { Test, Real },
                    DefaultValue = Test,
                };

                public static readonly SettingDescriptor PaymentActionType = new SettingDescriptor
                {
                    Name = "VirtoCommerce.Payment.AuthorizeNetPayment.PaymentActionType",
                    GroupName = "Payment|Authorize.Net Accept",
                    ValueType = SettingValueType.ShortText,
                    AllowedValues = new[] { Sale, AuthCapture, },
                    DefaultValue = Sale,
                };

                public static readonly SettingDescriptor ProcessPaymentAction = new SettingDescriptor
                {
                    Name = "VirtoCommerce.Payment.AuthorizeNetPayment.ProcessPaymentAction",
                    GroupName = "Payment|Authorize.Net Accept",
                    ValueType = SettingValueType.ShortText,
                    DefaultValue = "{storefrontURL}/cart/externalpaymentcallback"
                };

                public static readonly SettingDescriptor AcceptJSTestPath = new SettingDescriptor
                {
                    Name = "VirtoCommerce.Payment.AuthorizeNetPayment.AcceptJSTestPath",
                    GroupName = "Payment|Authorize.Net Accept.js",
                    ValueType = SettingValueType.ShortText,
                    DefaultValue = "https://jstest.authorize.net/v1/Accept.js"
                };

                public static readonly SettingDescriptor AcceptJSProdPath = new SettingDescriptor
                {
                    Name = "VirtoCommerce.Payment.AuthorizeNetPayment.AcceptJSProdPath",
                    GroupName = "Payment|Authorize.Net Accept.js",
                    ValueType = SettingValueType.ShortText,
                    DefaultValue = "https://js.authorize.net/v1/Accept.js"
                };

                public static IEnumerable<SettingDescriptor> AllSettings
                {
                    get
                    {
                        yield return Mode;
                        yield return PaymentActionType;
                        yield return ProcessPaymentAction;
                        yield return AcceptJSTestPath;
                        yield return AcceptJSProdPath;
                    }
                }
            }

            public static IEnumerable<SettingDescriptor> AllSettings
            {
                get
                {
                    return General.AllSettings;
                }
            }
        }
    }
}
