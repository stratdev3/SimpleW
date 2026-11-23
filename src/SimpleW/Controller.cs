namespace SimpleW {

    /// <summary>
    /// Controller is mandatory base class of all Controllers
    /// Inherit from this class or subclass
    /// </summary>
    public abstract class Controller {

        /// <summary>
        /// Gets the current HttpSession
        /// </summary>
        public HttpSession Session { get; set; } = default!;

        /// <summary>
        /// Gets the current HttpRequest
        /// </summary>
        public HttpRequest Request => Session.Request;

        /// <summary>
        /// Gets the current HttpResponse
        /// </summary>
        public HttpResponse Response => Session.Response;

        /// <summary>
        /// Gets the current resolved user.
        /// </summary>
        public HttpPrincipal Principal {
            get => Session.Principal;
            set => Session.Principal = value;
        }

        /// <summary>
        /// Gets the current HttpBag
        /// </summary>
        public HttpBag Bag => Session.Bag;

        /// <summary>
        /// Gets the metadata attached to the matched handler.
        /// </summary>
        public HandlerMetadataCollection Metadata => Session.Metadata;

        /// <summary>
        /// Called before any Controller.Method()
        /// </summary>
        public virtual void OnBeforeMethod() { }

    }

}