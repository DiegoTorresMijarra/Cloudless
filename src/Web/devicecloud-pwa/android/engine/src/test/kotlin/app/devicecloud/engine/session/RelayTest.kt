package app.devicecloud.engine.session

import java.net.ConnectException
import java.net.InetAddress
import java.net.ServerSocket
import java.net.Socket
import org.junit.Assert.assertEquals
import org.junit.Test

/** The cut of the network that the session tests rely on has to be complete when `down` returns. */
class RelayTest {
    @Test
    fun `nothing connects once down has returned`() {
        ServerSocket(0, 50, InetAddress.getByName("127.0.0.1")).use { server ->
            val late = (1..CUTS).count {
                Relay(server.localPort).use { relay ->
                    // One connection served: the relay is waiting for the next one.
                    Socket("127.0.0.1", relay.port).use { server.accept().close() }
                    relay.down()
                    try {
                        Socket("127.0.0.1", relay.port).close()
                        true
                    } catch (e: ConnectException) {
                        false
                    }
                }
            }
            assertEquals("connections accepted after down", 0, late)
        }
    }

    private companion object {
        const val CUTS = 500
    }
}
