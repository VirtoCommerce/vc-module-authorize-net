# Virto Commerce Authorize.Net Payment Module

The Authorize.Net payment module provides integration with Authorize.Net using <a href="http://developer.authorize.net/api" target="_blank">Accept.js</a> and <a href="https://developer.authorize.net/api/reference/index.html#accept-suite-create-an-accept-payment-transaction">Authorize.net API</a>.

## Features

* **Card payments with Accept.js.** The storefront sends the card to Authorize.Net from the browser and gets a one-time token (nonce). The card number and the card code never reach Virto Commerce.
* **Sale or Authorize/Capture**, with partial capture, partial and full refund, and void.
* **Saved cards (card on file)**, through the Payment module's stored credential contract (`ISupportStoredCredentialFlow`). Each card is a payment profile in the customer's Customer Information Manager (CIM) profile; Virto Commerce keeps only its IDs, brand, last 4 digits and expiry.
  * Save a card on the account page (**Account › Payment methods**), checked with a $0 authorization and the billing address.
  * Save the card of a checkout payment ("Save this card for future payments"). The card goes to the user who pays, also when a colleague pays an order of the same organization.
  * Pay at checkout with a saved card, without entering card data.
  * Charge a saved card without the customer present (merchant-initiated), e.g. subscription renewals. A repeated charge with the same idempotency key inside 8 hours is recognized as a duplicate and not charged twice.
  * Remove a saved card at Authorize.Net.
  * One CIM profile per customer, found by a merchant customer ID made from the user ID. A card added right after a checkout saved one goes to that profile, though Authorize.Net doesn't find a new profile by its merchant customer ID right away.
  * Clear messages for the customer: a declined card or mismatched card details, the same card checked again within 2 minutes ("wait two minutes"), and the 10 cards a CIM profile can hold ("remove a card you no longer use").

## Store settings UI

![Store settings](docs/media/authorize-net-store-settings.png)

## Settings

The module can be configured in the following places:
- Platform config file: appsettings.json
- Store-specific settings: Stores -> (your store) -> Payment methods -> Authorize.Net -> Settings

Confidential Authorize.Net account settings should be configured in appsetting.json:
* **API login id** - Authorize.Net API login ID from credentials
* **Transaction key** - Authorize.Net transaction key from credentials

```json
"Payments": {
    "AuthorizeNet": {
        "ApiLogin": "Your api login", 
        "TxnKey": "Your transaction key",
    }
}
```

Tokenized card transactions sent through a card vault proxy (for example, the Skyflow module) are refused unless the proxy is allowed in appsettings.json:
* **AllowedProxyEndpoints** - absolute URLs the transaction may be sent to. An entry that ends with `/` also allows every path below it. Default: empty.
* **AllowedProxyHttpClientNames** - names of the registered HTTP clients the transaction may be sent with. Default: empty.

```json
"Payments": {
    "AuthorizeNet": {
        "AllowedProxyEndpoints": [ "https://<vault-id>.gateway.skyflowapis.com/v1/gateway/outboundRoutes/<route-id>/xml/v1/request.api" ],
        "AllowedProxyHttpClientNames": [ "Skyflow" ]
    }
}
```

Nonconfidential settings should be configured at Store-specific settings - Stores -> (your store) -> Payment methods -> Authorize.Net -> Settings:
* **Mode** - Authorize.Net payment gateway mode: test or real.
* **Process Payment action URL** - URL for post process payment in VC Storefront: {put storefront url here}/api/payments/an/registerpayment.
* **Payment action type** - Action type of payment: Sale or Authorize/Capture. In "Sale" mode a transaction is automatically submitted for settlement. In "Authorize/Capture" the transaction amount is sent for authorization only. The merchant must manually capture the transaction in the Merchant Interface.


## Authorize.Net account setup

Check these settings in the Authorize.Net Merchant Interface (Account › Settings) before taking payments, and in the sandbox before testing.

| What | Where | Why |
|---|---|---|
| **API Login ID and Transaction Key** | Account › Security Settings › API Credentials & Keys | Go to `Payments:AuthorizeNet` in appsettings.json (above). The Accept.js public client key is fetched with them; nothing else is needed. |
| **Currency** | Fixed for the account (the sandbox one is chosen at sign-up) | Orders must be in the account's currency. Another currency is refused with reason code **39**. Give the store that currency and prices in it. |
| **Card Code Verification filter** | Account › Security Settings › Basic Fraud Settings › Card Code Verification | A saved card is charged without the card code, so its CVV response is **P** (not processed). If "P" is set to reject, every payment with a saved card and every subscription renewal is declined with reason code **65**. Do not reject "P". Keep rejecting **N** (does not match): a card added with a wrong card code is then refused, and the customer is asked to check the card details. |
| **Address Verification Service (AVS) filter** | Account › Security Settings › Basic Fraud Settings › Address Verification Service | Adding a card sends its billing address. Rejected AVS responses refuse the card with reason codes **27**, **45** or **127**; the customer is asked to check the details. Charges of a saved card use the address stored with it. |
| **Fraud Detection Suite** | Account › Fraud Detection Suite | Filters set to "hold for review" make Authorize.Net accept a payment and hold it (reason code **252**). The module does not treat a held payment as paid. |
| **Customer Information Manager** | Included in the account | Saved cards are CIM payment profiles. A customer profile holds at most 10 cards (error **E00042**). |

Saved cards in the storefront also need:

* The **Authorize.Net payment method active** in the store: the account's **Payment methods** page and its menu link appear only when the store has a payment method that saves cards.
* **Mode** set to **Test** for the sandbox (Accept.js test path and the `apitest.authorize.net` endpoint) and to **Real** for production; the API credentials must be from the same environment.

## Documentation
* [Authorize.Net module user documentation](https://docs.virtocommerce.org/platform/user-guide/authorize-net/overview/)
* [Authorize.Net module developer documentation](https://docs.virtocommerce.org/platform/developer-guide/Fundamentals/Payments/authorize-net/)
* [Payment methods configuration](https://docs.virtocommerce.org/platform/developer-guide/Configuration-Reference/appsettingsjson/#payments)
* [View on GitHub](https://github.com/VirtoCommerce/vc-module-authorize-net)


## References
* [Deployment](https://docs.virtocommerce.org/platform/developer-guide/Tutorials-and-How-tos/Tutorials/deploy-module-from-source-code/)
* [Installation](https://docs.virtocommerce.org/platform/user-guide/modules-installation/)
* [Home](https://virtocommerce.com)
* [Community](https://www.virtocommerce.org)
* [Download latest release](https://github.com/VirtoCommerce/vc-module-authorize-net/releases/latest)

## License

Copyright (c) Virto Solutions LTD.  All rights reserved.

Licensed under the Virto Commerce Open Software License (the "License"); you
may not use this file except in compliance with the License. You may
obtain a copy of the License at

<http://virtocommerce.com/opensourcelicense>

Unless required by applicable law or agreed to in writing, software
distributed under the License is distributed on an "AS IS" BASIS,
WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or
implied.
