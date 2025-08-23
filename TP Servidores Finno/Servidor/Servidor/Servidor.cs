using System;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

class Servidor
{
    const int PUERTO = 1234;
    const string PALABRA_ENVIO = "Cambio";
    const string PALABRA_FIN = "Fuera";

    static void Main()
    {
        var escuchador = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);

        try
        {
            escuchador.Bind(new IPEndPoint(IPAddress.Any, PUERTO));
            escuchador.Listen(1);
            Console.WriteLine($"Servidor escuchando en 0.0.0.0:{PUERTO} ...");

            using Socket conexion = escuchador.Accept();
            Console.WriteLine($"Cliente conectado: {conexion.RemoteEndPoint}");

            byte[] bloqueBytes = new byte[4096];
            var textoAcumulado = new StringBuilder();
            bool cerrarConexion = false;

            while (!cerrarConexion)
            {
                int recibidos = conexion.Receive(bloqueBytes, 0, bloqueBytes.Length, SocketFlags.None);
                if (recibidos <= 0)
                {
                    Console.WriteLine("El cliente cerró la conexión.");
                    break;
                }

                // Acumular lo recibido (UTF-8)
                textoAcumulado.Append(Encoding.UTF8.GetString(bloqueBytes, 0, recibidos));

                // Extraer todos los mensajes completos: solo separa si encuentra "Cambio" al final de una línea
                while (IntentarExtraerMensaje(ref textoAcumulado, PALABRA_ENVIO, out string mensajeIncluyeEnvio))
                {
                    // El servidor ya NO imprime prefijo/sufijo: eso lo manda el cliente dentro del mensaje
                    string contenido = QuitarPalabraFinal(mensajeIncluyeEnvio, PALABRA_ENVIO);

                    // Mostrar tal cual llegó (incluye los separadores que armó el cliente)
                    Console.Write(contenido);

                    // ¿El contenido termina con "Fuera"? Cerramos.
                    if (contenido.TrimEnd().EndsWith(PALABRA_FIN, StringComparison.OrdinalIgnoreCase))
                    {
                        Console.WriteLine("\nSe recibió 'Fuera' al final del mensaje. Cerrando conexión…");
                        cerrarConexion = true;
                        break;
                    }
                }
            }

            try { conexion.Shutdown(SocketShutdown.Both); } catch { /* puede estar ya cerrado */ }
        }
        catch (SocketException ex)
        {
            Console.WriteLine($"Error de socket: {ex.Message} (¿Puerto {PUERTO} en uso? ¿Firewall?)");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Error inesperado: {ex.Message}");
        }
        finally
        {
            escuchador.Close();
            Console.WriteLine("Servidor finalizado. Presiona una tecla para salir…");
            Console.ReadKey();
        }
    }

    // Busca el final de mensaje como: ... "Cambio" [espacios] (CRLF|LF)
    // Esto evita cortar cuando aparece "cambio" en el medio del texto.
    static bool IntentarExtraerMensaje(ref StringBuilder acumulado, string palabraEnvio, out string mensajeIncluyeEnvio)
    {
        mensajeIncluyeEnvio = string.Empty;
        string texto = acumulado.ToString();

        // Coincide con el PRIMER "Cambio" que esté al final de una línea (y consume el salto)
        // (?is) -> . coincide con saltos | no sensible a mayúsc/minúsc
        var patron = @"(?is)^(.*?)" + Regex.Escape(palabraEnvio) + @"[ \t]*\r?\n";
        var coincide = Regex.Match(texto, patron);
        if (!coincide.Success) return false;

        string cuerpo = coincide.Groups[1].Value;  // todo el mensaje sin el token ni el salto
        mensajeIncluyeEnvio = cuerpo + palabraEnvio;

        // Consumir lo ya procesado (token + salto)
        string resto = texto.Substring(coincide.Length);
        acumulado.Clear();
        acumulado.Append(resto);
        return true;
    }

    static string QuitarPalabraFinal(string texto, string palabra)
    {
        var patron = @"(?is)[ \t\r\n]*" + Regex.Escape(palabra) + @"[ \t\r\n]*$";
        return Regex.Replace(texto, patron, "");
    }
}
