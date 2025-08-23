using System;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

class Cliente
{
    const int PUERTO = 1234;
    const string PALABRA_ENVIO = "Cambio";
    const string PALABRA_FIN = "Fuera";

    static bool TerminaConPalabra(string texto, string palabra)
        => texto.TrimEnd().EndsWith(palabra, StringComparison.OrdinalIgnoreCase);

    static void Main()
    {
        Console.Write("IP del servidor (Enter = 127.0.0.1): ");
        string? ipServidor = Console.ReadLine();
        if (string.IsNullOrWhiteSpace(ipServidor)) ipServidor = "127.0.0.1";

        try
        {
            var puntoConexion = new IPEndPoint(IPAddress.Parse(ipServidor), PUERTO);
            using var conexion = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);

            Console.WriteLine($"Conectando a {puntoConexion.Address}:{PUERTO} ...");
            conexion.Connect(puntoConexion);
            Console.WriteLine("Conexión establecida.\n");
            Console.WriteLine("Escribe tu mensaje en múltiples líneas.");
            Console.WriteLine($"Para ENVIAR, termina la ÚLTIMA línea con \"{PALABRA_ENVIO}\".");
            Console.WriteLine($"Para FINALIZAR, el contenido (sin el \"{PALABRA_ENVIO}\") debe terminar con \"{PALABRA_FIN}\".");
            Console.WriteLine("Ejemplo de última línea: \"… texto … Fuera Cambio\"\n");

            while (true)
            {
                // Armar el texto del usuario hasta que termine con "Cambio"
                var constructorTexto = new StringBuilder();
                while (true)
                {
                    string? linea = Console.ReadLine();
                    if (linea is null) continue;

                    constructorTexto.AppendLine(linea);

                    if (TerminaConPalabra(linea, PALABRA_ENVIO))
                        break; // listo para enviar
                }

                // El texto crudo incluye la palabra "Cambio" en la última línea
                string mensajeTexto = constructorTexto.ToString();
                if (string.IsNullOrWhiteSpace(mensajeTexto))
                {
                    Console.WriteLine("Mensaje vacío. No se envía.");
                    continue;
                }

                // Quitar "Cambio" (solo si está realmente al final)
                string contenidoSinEnvio = QuitarPalabraFinal(mensajeTexto, PALABRA_ENVIO).TrimEnd('\r', '\n');

                // Agregar separadores en el CLIENTE (como pediste)
                string mensajeFinal =
                    "\n---- MENSAJE ----\n" +
                    contenidoSinEnvio + "\n" +
                    "-----------------\n";

                // Para que el servidor pueda segmentar, enviamos el token de cierre de mensaje al final:
                string mensajeParaEnviar = mensajeFinal + PALABRA_ENVIO + "\n";

                byte[] datosBytes = Encoding.UTF8.GetBytes(mensajeParaEnviar);
                conexion.Send(datosBytes, 0, datosBytes.Length, SocketFlags.None);

                // Si el CONTENIDO termina con "Fuera", cerramos
                if (contenidoSinEnvio.TrimEnd().EndsWith(PALABRA_FIN, StringComparison.OrdinalIgnoreCase))
                {
                    Console.WriteLine("Cierre solicitado (…Fuera).");
                    break;
                }

                Console.WriteLine("(Enviado. Escribe el próximo mensaje…)");
            }

            conexion.Shutdown(SocketShutdown.Both);
            Console.WriteLine("Conexión cerrada.");
        }
        catch (FormatException)
        {
            Console.WriteLine("La IP no tiene un formato válido. Ej.: 192.168.0.11");
        }
        catch (SocketException ex)
        {
            Console.WriteLine($"Error de socket: {ex.Message} (¿Servidor encendido? ¿Firewall/puerto {PUERTO} abierto?)");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Error inesperado: {ex.Message}");
        }
    }

    // Quita la palabra (p. ej. "Cambio") solo si está al final (con espacios/saltos finales)
    static string QuitarPalabraFinal(string texto, string palabra)
    {
        var patron = @"(?is)[ \t\r\n]*" + Regex.Escape(palabra) + @"[ \t\r\n]*$";
        return Regex.Replace(texto, patron, "");
    }
}
