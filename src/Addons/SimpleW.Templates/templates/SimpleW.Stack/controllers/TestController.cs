using SimpleW;


namespace ModuleName {

    /// <summary>
    /// Test Controller
    /// </summary>
    [Route("/test")]
    public class TestController : Controller {

        public static int counter = 0;

        [Route("GET", "/helloworld")]
        public object HelloWorld() {
            return new { message = "Hello World !" };
        }

        [Route("GET", "/counter")]
        public object Counter() {
            counter++;
            return new { counter };
        }

    }

}
