namespace AA.PangoApp.Payments.Interface.Dtos
{
    public class GeneratePaymentRequest
    {
        public decimal Amount { get; set; }
        public string Currency { get; set; }
        public int ComPort { get; set; }
        public int Bauds { get; set; }
        public int TimeoutInSeconds { get; set; }

        /// <summary>Instruccion opcional sobre el numero de referencia de la transaccion, para
        /// poder reproducir a pedido los casos que exige la certificacion. Vacio o nulo es el
        /// comportamiento normal; un proveedor que no la entienda simplemente la ignora.</summary>
        public string ReferenceMode { get; set; }

        public string ClientTransactionId { get; set; }

    }
}
