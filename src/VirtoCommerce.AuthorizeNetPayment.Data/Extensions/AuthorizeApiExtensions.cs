using AuthorizeNet.Api.Contracts.V1;
using VirtoCommerce.AuthorizeNetPayment.Core.Models;

namespace VirtoCommerce.AuthorizeNetPayment.Data.Extensions
{
    public static class AuthorizeApiExtensions
    {
        // Field lengths Authorize.Net accepts in billTo (createTransactionRequest).
        // A longer value fails the whole transaction with E00003, so it is cut instead.
        public const int MaxNameLength = 50;
        public const int MaxAddressLength = 60;
        public const int MaxCityLength = 40;
        public const int MaxStateLength = 40;
        public const int MaxZipLength = 20;
        public const int MaxCountryLength = 60;

        public static bool IsSuccessfulApiResponse(this messageTypeEnum messageType)
        {
            return messageType == messageTypeEnum.Ok;
        }

        /// <summary>
        /// Converts a billing address to Authorize.Net's <c>customerAddressType</c>.
        /// Returns null when there is nothing to send, so no empty <c>billTo</c> goes to the gateway.
        /// </summary>
        public static customerAddressType ToCustomerAddress(this AuthorizeNetBillingAddress address)
        {
            var cut = address.CutToGatewayLimits();

            return cut == null ? null : new customerAddressType
            {
                firstName = cut.FirstName,
                lastName = cut.LastName,
                address = cut.Address,
                city = cut.City,
                state = cut.State,
                zip = cut.Zip,
                country = cut.Country,
            };
        }

        /// <summary>
        /// A copy of the address with blank fields left out and each field trimmed and cut to the length the gateway accepts.
        /// Null when the address is null or has no field filled in.
        /// </summary>
        public static AuthorizeNetBillingAddress CutToGatewayLimits(this AuthorizeNetBillingAddress address)
        {
            if (address == null)
            {
                return null;
            }

            var result = new AuthorizeNetBillingAddress
            {
                FirstName = Cut(address.FirstName, MaxNameLength),
                LastName = Cut(address.LastName, MaxNameLength),
                Address = Cut(address.Address, MaxAddressLength),
                City = Cut(address.City, MaxCityLength),
                State = Cut(address.State, MaxStateLength),
                Zip = Cut(address.Zip, MaxZipLength),
                Country = Cut(address.Country, MaxCountryLength),
            };

            var isEmpty = result.FirstName == null && result.LastName == null && result.Address == null &&
                          result.City == null && result.State == null && result.Zip == null && result.Country == null;

            return isEmpty ? null : result;
        }

        private static string Cut(string value, int maxLength)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            value = value.Trim();

            return value.Length <= maxLength ? value : value[..maxLength].TrimEnd();
        }
    }
}
