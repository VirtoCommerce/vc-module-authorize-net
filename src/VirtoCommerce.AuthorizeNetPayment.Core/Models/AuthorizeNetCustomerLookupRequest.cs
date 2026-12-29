namespace VirtoCommerce.AuthorizeNetPayment.Core.Models
{
    /// <summary>
    /// Finds a customer profile in the Customer Information Manager by the merchant-assigned customer ID, or checks that
    /// the profile with <see cref="CustomerProfileId"/> still exists.
    /// </summary>
    public class AuthorizeNetCustomerLookupRequest : AuthorizeNetBaseRequest
    {
        public string MerchantCustomerId { get; set; }

        /// <summary>When set, the profile is looked up by its ID instead of the merchant customer ID.</summary>
        public string CustomerProfileId { get; set; }
    }
}
