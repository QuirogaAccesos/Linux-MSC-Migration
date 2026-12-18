using log4net;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.IO;
using System.Net;
using System.Text;

namespace AA.PangoApp.Payments.Verizon
{
    /// <summary>
    ///  Thin HTTP client for the Evertec/Verizon "ECR API" (ECR Emulator protocol).
    ///  Every endpoint is a synchronous POST of a small JSON body to http://host:port/{command},
    ///  authenticated with a static "api_key" header, and the terminal itself blocks the HTTP
    ///  response until the card operation finishes (approve/decline/timeout). VerizonPaymentManager
    ///  polls /status alongside a /sale to tell "still working" apart from "stopped answering".
    /// </summary>
    internal class EcrClient
    {
        private readonly string _host;
        private readonly int _port;
        private readonly string _apiKey;
        private readonly int _timeoutSeconds;

        private ILog log = LogManager.GetLogger("Verizon.EcrClient");

        public EcrClient(string host, int port, string apiKey, int timeoutSeconds)
        {
            _host = host;
            _port = port;
            _apiKey = apiKey;
            _timeoutSeconds = timeoutSeconds <= 0 ? 30 : timeoutSeconds;
        }

        /// <summary>
        ///  Posts a JSON body to the given ECR command (e.g. "logon", "sale", "void") and
        ///  returns the parsed JSON response, whether the HTTP call succeeded or returned
        ///  an error status (the ECR terminal returns JSON error bodies too).
        /// </summary>
        public JObject Post(string command, object body)
        {
            return Post(command, body, _timeoutSeconds);
        }

        /// <summary>Same call with a per-request timeout. A /sale can legitimately stay open for
        /// minutes while the customer works the card, whereas a /status poll should answer at
        /// once - one shared timeout can't serve both.</summary>
        public JObject Post(string command, object body, int timeoutSeconds)
        {
            var url = string.Format("http://{0}:{1}/{2}", _host, _port, command);
            var json = JsonConvert.SerializeObject(body);

            log.Debug("POST " + url + " -> " + json);

            var request = (HttpWebRequest)WebRequest.Create(url);
            request.Method = "POST";
            request.ContentType = "application/json";
            request.Accept = "application/json";
            request.Headers["api_key"] = _apiKey;
            var effectiveTimeout = (timeoutSeconds <= 0 ? _timeoutSeconds : timeoutSeconds) * 1000;
            request.Timeout = effectiveTimeout;
            request.ReadWriteTimeout = effectiveTimeout;

            var bytes = Encoding.UTF8.GetBytes(json);
            request.ContentLength = bytes.Length;

            using (var requestStream = request.GetRequestStream())
            {
                requestStream.Write(bytes, 0, bytes.Length);
            }

            try
            {
                using (var response = (HttpWebResponse)request.GetResponse())
                {
                    return ReadJsonResponse(command, response);
                }
            }
            catch (WebException wex) when (wex.Response is HttpWebResponse errorResponse)
            {
                // The ECR terminal returns JSON bodies describing the failure even on
                // non-200 statuses (e.g. rejected logon, invalid session), so try to read it
                // instead of surfacing a bare "500" to the caller.
                log.Warn("HTTP " + (int)errorResponse.StatusCode + " on " + command + ": " + wex.Message);
                return ReadJsonResponse(command, errorResponse);
            }
        }

        private JObject ReadJsonResponse(string command, HttpWebResponse response)
        {
            using (var responseStream = response.GetResponseStream())
            using (var reader = new StreamReader(responseStream, Encoding.UTF8))
            {
                var responseJson = reader.ReadToEnd();
                log.Debug("RESPONSE " + command + " -> " + responseJson);
                return JObject.Parse(responseJson);
            }
        }
    }
}
