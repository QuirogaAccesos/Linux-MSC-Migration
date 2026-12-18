using AA.PangoApp.Payments.Interface;
using AA.PangoApp.Payments.Interface.Dtos;
using log4net;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.Linq;
using System.Xml.Linq;

namespace AA.LinuxController
{
    public class LinuxControllerPaymentManager : PaymentManagerAbstract
    {
        private ILog log = LogManager.GetLogger("LinuxControllerPaymentManager");

        private static int maxPurchaseTimeout = int.Parse(ConfigurationManager.AppSettings["PaymentProcessor-LinuxController-MaxPurchaseTimeout"] ?? "120");

        private const string CardInsertedMessage = "CARDINSERTED";
        private const string CancelRequest = "{\"3\":{\"cancelPayment\":1}}";

        private readonly LinuxControllerClient client = new LinuxControllerClient();
        private volatile bool cardInserted = false;

        public LinuxControllerPaymentManager()
        {
            client.MessageReceived += Client_MessageReceived;
        }

        public override GeneratePaymentResponse ProcessPayment(GeneratePaymentRequest request)
        {
            int amountInPennies = Convert.ToInt32(request.Amount * 100);
            string clientTransactionId = string.IsNullOrEmpty(request.ClientTransactionId) ? DateTime.Now.ToString("yyMMddHHmmss") : request.ClientTransactionId;

            log.Debug("Transaction Type: Sale for " + ((decimal)amountInPennies / 100).ToString("N2") + " - ClientTransactionId: " + clientTransactionId);

            try
            {
                cardInserted = false;
                CurrentReaderStatus = CurrentReaderStatus.WaitingForCard;

                var paymentData = new JObject(
                    new JProperty("amountInPennies", amountInPennies),
                    new JProperty("clientTransactionID", clientTransactionId),
                    new JProperty("testEth", false));
                if (!string.IsNullOrEmpty(request.ReferenceMode))
                    paymentData.Add("referenceMode", request.ReferenceMode);

                var paymentRequest = new JObject(new JProperty("3", paymentData));

                LinuxControllerResponse response = client.Send(paymentRequest.ToString(Formatting.None), maxPurchaseTimeout * 1000);

                if (response == null)
                {
                    if (!cardInserted)
                        CancelPayment();

                    //se perdio la respuesta, se pregunta por el resultado de la venta
                    GeneratePaymentResponse queryResult = QueryPayment(clientTransactionId);
                    if (queryResult != null)
                        return queryResult;

                    var unknown = ErrorResponse(clientTransactionId, "NO RESPONSE FROM LINUX CONTROLLER", "");
                    unknown.TransactionStatus = (int)ProcessPaymentStatus.Undefined;
                    return unknown;
                }

                return MapResponse(response, clientTransactionId);
            }
            catch (Exception ex)
            {
                log.Error("Error occured when processing the payment - " + ex.Message, ex);
                return ErrorResponse(clientTransactionId, ex.Message, "");
            }
            finally
            {
                CurrentReaderStatus = CurrentReaderStatus.Idle;
            }
        }

        public GeneratePaymentResponse QueryPayment(string clientTransactionId)
        {
            var queryRequest = new JObject(new JProperty("3", new JObject(new JProperty("queryPayment", clientTransactionId))));

            LinuxControllerResponse response;
            using (var queryClient = new LinuxControllerClient())
            {
                response = queryClient.Send(queryRequest.ToString(Formatting.None), maxPurchaseTimeout * 1000);
            }

            if (response == null)
            {
                log.Error("NO RESPONSE FROM LINUX CONTROLLER TO PAYMENT QUERY " + clientTransactionId);
                return null;
            }

            log.Info("Payment query " + clientTransactionId + ": " + response.Message);

            if (response.HTTPStatus == 404)
                return ErrorResponse(clientTransactionId, "NO RESPONSE FROM LINUX CONTROLLER", "");

            return MapResponse(response, clientTransactionId);
        }

        private GeneratePaymentResponse MapResponse(LinuxControllerResponse response, string clientTransactionId)
        {
            JObject deviceResponse = null;
            if (!string.IsNullOrEmpty(response.DeviceResponse))
            {
                try
                {
                    deviceResponse = JObject.Parse(response.DeviceResponse);
                }
                catch (JsonException ex)
                {
                    log.Error("INVALID PAYMENT DEVICE RESPONSE - " + ex.Message);
                }
            }

            log.Debug("Payment response: " + response.Message + " - LastTransactionStatus: " + deviceResponse?.Value<string>("LastTransactionStatus"));

            if (deviceResponse == null)
            {
                var error = ErrorResponse(clientTransactionId, response.Message, "");
                if (response.Message != null && response.Message.Contains("OUTCOME UNKNOWN"))
                    error.TransactionStatus = (int)ProcessPaymentStatus.Undefined;
                return error;
            }

            if (deviceResponse.Value<string>("Provider") == "Verizon")
                return MapVerizonResponse(deviceResponse);

            if (deviceResponse.Value<bool?>("Timeout") == true)
                return ErrorResponse(clientTransactionId, response.Message, "Timeout reading card");

            string lastOperation = deviceResponse.Value<string>("LastOperation");
            XElement receipt = ParseReceipt(lastOperation);
            string xmlData = receipt != null ? lastOperation : null;

            string errorCode = receipt?.Element("TransactionData")?.Element("Error")?.Value;
            var data = new Dictionary<string, string>();
            if (!string.IsNullOrEmpty(errorCode))
                data["Err code"] = errorCode;

            if (response.OperationResult && deviceResponse.Value<bool?>("Success") == true)
            {
                string transactionRef = receipt?.Element("Gateway")?.Descendants("CardEaseReference")
                    .Select(x => x.Value).FirstOrDefault(x => !string.IsNullOrEmpty(x)) ?? "";
                log.Debug("Data Transaction Reference:" + transactionRef);

                return new GeneratePaymentResponse
                {
                    TransactionApproved = true,
                    TransactionStatus = (int)ProcessPaymentStatus.Approved,
                    TransactionNumber = clientTransactionId,
                    TransactionId = transactionRef,
                    Data = data,
                    XmlData = xmlData,
                    HasError = false,
                    ErrorMessage = "",
                    UIErrorMessage = ""
                };
            }

            if (deviceResponse.Value<bool?>("ExceptionEncountered") == true)
            {
                string rpLog = deviceResponse.Value<string>("Log");
                return ErrorResponse(clientTransactionId, string.IsNullOrEmpty(rpLog) ? response.Message : rpLog, "");
            }

            if (receipt == null)
                return ErrorResponse(clientTransactionId, response.Message + " " + deviceResponse.Value<string>("LastTransactionStatus"), "");

            string errorMessage = "Error Code: " + errorCode;
            string acquirerResponseCode = receipt.Element("Gateway")?.Descendants("AcquirerResponseCode").Select(x => x.Value).FirstOrDefault();
            if (!string.IsNullOrEmpty(acquirerResponseCode))
                errorMessage += " Acquirer Response Code: " + acquirerResponseCode;

            bool denied = deviceResponse.Value<string>("LastTransactionStatus") == "Status outcome bad";

            return new GeneratePaymentResponse
            {
                TransactionApproved = false,
                TransactionStatus = (int)(denied ? ProcessPaymentStatus.Denied : ProcessPaymentStatus.Error),
                TransactionNumber = clientTransactionId,
                Data = data,
                XmlData = xmlData,
                HasError = !denied,
                ErrorMessage = errorMessage,
                UIErrorMessage = ""
            };
        }

        private GeneratePaymentResponse MapVerizonResponse(JObject deviceResponse)
        {
            var result = deviceResponse.ToObject<GeneratePaymentResponse>();
            log.Debug("Verizon response: " + result.ErrorMessage + " - Status: " + result.TransactionStatus);
            return result;
        }

        private XElement ParseReceipt(string lastOperation)
        {
            if (string.IsNullOrEmpty(lastOperation) || !lastOperation.TrimStart().StartsWith("<"))
                return null;

            try
            {
                return XDocument.Parse(lastOperation).Root;
            }
            catch (Exception ex)
            {
                log.Error("INVALID RECEIPT XML - " + ex.Message);
                return null;
            }
        }

        private GeneratePaymentResponse ErrorResponse(string clientTransactionId, string errorMessage, string uiErrorMessage)
        {
            return new GeneratePaymentResponse
            {
                TransactionApproved = false,
                TransactionStatus = (int)ProcessPaymentStatus.Error,
                TransactionNumber = clientTransactionId,
                Data = null,
                HasError = true,
                ErrorMessage = errorMessage,
                UIErrorMessage = uiErrorMessage
            };
        }

        private void CancelPayment()
        {
            using (var cancelClient = new LinuxControllerClient())
            {
                LinuxControllerResponse response = cancelClient.Send(CancelRequest, 5000);
                log.Info("Payment cancel sent to Linux Controller: " + (response != null ? response.Message : "NO RESPONSE"));
            }
        }

        private void Client_MessageReceived(object sender, string message)
        {
            if (message.Trim() == CardInsertedMessage)
            {
                cardInserted = true;
                CurrentReaderStatus = CurrentReaderStatus.CardInserted;
            }
        }
    }
}