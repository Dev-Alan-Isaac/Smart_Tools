namespace Smart_Tools.WPF.Views
{
    /// <summary>
    /// WebSocket Client: the API Tester page fixed to its WebSocket half (connect, send, the traffic log).
    /// Split out of the API Tester on 2026-12-11; both share <see cref="ApiTesterView"/> and ApiManager.
    /// </summary>
    public sealed class WebSocketClientView : ApiTesterView
    {
        public WebSocketClientView() : base(webSocket: true) { }
    }
}
