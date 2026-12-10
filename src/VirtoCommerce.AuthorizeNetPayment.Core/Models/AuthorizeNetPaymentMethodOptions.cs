using System.Collections.Generic;

namespace VirtoCommerce.AuthorizeNetPayment.Core.Models
{
    public class AuthorizeNetPaymentMethodOptions
    {
        /// <summary>
        /// AuthorizeNET API Login ID
        /// </summary>
        public string ApiLogin { get; set; }

        /// <summary>
        /// AuthorizeNET API Transaction Key
        /// </summary>
        public string TxnKey { get; set; }

        /// <summary>
        /// Absolute URLs that a tokenized card transaction may be sent to through a proxy, such as a card vault gateway route.
        /// An entry that ends with "/" also allows every path below it. Empty by default, so tokenized card transactions are refused.
        /// </summary>
        public IList<string> AllowedProxyEndpoints { get; set; } = new List<string>();

        /// <summary>
        /// Names of the registered HTTP clients that a tokenized card transaction may be sent with. Empty by default.
        /// </summary>
        public IList<string> AllowedProxyHttpClientNames { get; set; } = new List<string>();
    }
}
