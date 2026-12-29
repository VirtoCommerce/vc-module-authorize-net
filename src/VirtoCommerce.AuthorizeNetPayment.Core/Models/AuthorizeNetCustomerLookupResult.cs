using System.Collections.Generic;

namespace VirtoCommerce.AuthorizeNetPayment.Core.Models
{
    /// <summary>
    /// The customer profile found by the merchant customer ID. A lookup can fail for other reasons than a missing profile,
    /// for example when several profiles carry the same merchant customer ID.
    /// </summary>
    public class AuthorizeNetCustomerLookupResult : AuthorizeNetBaseResult
    {
        public string CustomerProfileId { get; set; }

        /// <summary>True when Authorize.Net has no profile with this merchant customer ID (record not found).</summary>
        public bool IsNotFound { get; set; }

        public IList<AuthorizeNetTransactionMessage> Errors { get; set; } = new List<AuthorizeNetTransactionMessage>();
    }
}
